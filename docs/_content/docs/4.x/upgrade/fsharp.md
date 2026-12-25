---
title: "Upgrade an F# project"
description: The four compiler errors an F# project gets with Quartz 4.x, and how to fix each one.
---

Four changes in 4.x show up as F# errors. Each can cause many more further down, because F# then no longer knows the types. Fix them from the top of the file, and build after each one.

[`src/Quartz.Examples.FSharp`](https://github.com/quartznet/quartznet/tree/main/src/Quartz.Examples.FSharp) is a complete application with all the code below.

| Error | Cause |
|---|---|
| [`FS0856`](#fs0856-execute-has-a-second-parameter) | `Execute` has a second parameter |
| [`FS0041`, `ScheduleJob`](#fs0041-which-schedulejob) | F# cannot choose an overload |
| [`FS0041`, `AwaitTask`](#fs0041-asyncawaittask) | The methods return `ValueTask` |
| [`FS0039`](#fs0039-stdschedulerfactory) | `StdSchedulerFactory` is gone |

## FS0856: Execute has a second parameter

Write both parameters, with their types:

<!-- Not a compiled sample: the samples project is C#. Copied from src/Quartz.Examples.FSharp/GreetJob.fs:27 -->

```fsharp
member _.Execute(context: IJobExecutionContext, cancellationToken: CancellationToken) : ValueTask =
    ValueTask(
        task {
            do! Task.Delay(TimeSpan.FromMilliseconds 1.0, cancellationToken)
            printfn "GreetJob fired at %O" context.FireTimeUtc
            Firings.record ()
        }
    )
```

- Do not write `?cancellationToken`, although the error message does. That gives you an `option`, and the error `FS0001`.
- F# has no `valueTask` expression. Pass a `task` to the constructor of `ValueTask`. The `upcast task { … }` of 3.x gives the error `FS0013`.

## FS0041: which ScheduleJob

4.x has more overloads, so F# has to know the type of each argument. Add the types to the parameters:

<!-- Not a compiled sample: the samples project is C#. Copied from src/Quartz.Examples.FSharp/Standalone.fs:39 -->

```fsharp
let scheduleOne (scheduler: IScheduler) (job: IJobDetail) (trigger: ITrigger) : Task<DateTimeOffset> =
    task {
        return! scheduler.ScheduleJob(job, trigger)
    }
```

The same helps with every other method of `IScheduler` that has overloads.

## FS0041: Async.AwaitTask

`Async.AwaitTask` does not take a `ValueTask`. In a `task` expression, you do not need it:

<!-- Not a compiled sample: the samples project is C#. Copied from src/Quartz.Examples.FSharp/Standalone.fs:45 -->

```fsharp
let start (scheduler: IScheduler) : Task<unit> =
    task {
        do! scheduler.Start()
    }
```

In an `async` expression, convert the value first. Call `AsTask` only once for each value:

<!-- Not a compiled sample: the samples project is C#. Copied from src/Quartz.Examples.FSharp/Standalone.fs:52 -->

```fsharp
let stop (scheduler: IScheduler) : Async<unit> =
    async {
        do! scheduler.Shutdown(waitForJobsToComplete = true).AsTask() |> Async.AwaitTask
    }
```

## FS0039: StdSchedulerFactory

Build the scheduler with `QuartzSchedulerBuilder`. End each callback with `ignore`:

<!-- Not a compiled sample: the samples project is C#. Copied from src/Quartz.Examples.FSharp/Standalone.fs:10 -->

```fsharp
let buildFactory () : StandaloneSchedulerFactory =
    QuartzSchedulerBuilder
        .Create(fun q ->
            q
                .ConfigureScheduler(fun options -> options.InstanceName <- "fsharp-example")
                .UseInMemoryStore()
            |> ignore)
        .Build()
```

Dispose the factory at the end, in a `task`, with `do! factory.DisposeAsync()`.

In an application with a host, use `AddQuartz`:

<!-- Not a compiled sample: the samples project is C#. Copied from src/Quartz.Examples.FSharp/Hosting.fs:21 -->

```fsharp
builder.Services
    .AddQuartz(fun q ->
        q
            .UseInMemoryStore()
            .ScheduleJob<GreetJob>(fun trigger ->
                trigger.WithIdentity("greet-hosted", "fsharp").StartNow() |> ignore)
        |> ignore)
    .AddQuartzHostedService(fun options -> options.WaitForJobsToComplete <- true)
|> ignore
```

## Next

- [Upgrade from 3.x](index.md)
- [Jobs, job data and job factories](jobs.md)
- [Use Quartz without a host](../configuration/without-a-host.md)
