---
title: Use Quartz inside a library
description: Schedule work from a package without taking over the scheduler of the app that uses it.
moved_from: [/how-tos/embedding-quartz-in-a-library/]
---

Add your jobs to the scheduler that the app already has. `ConfigureAllQuartzSchedulers` does this from your own `Add…` method:

<!-- snippet: sample_extend_libraries_contribute -->
```csharp
public static class OutboxServiceCollectionExtensions
{
    public static IServiceCollection AddAcmeOutbox(this IServiceCollection services)
    {
        // a second call must not add everything twice
        if (services.Any(service => service.ServiceType == typeof(OutboxMarker)))
        {
            return services;
        }

        services.AddSingleton<OutboxMarker>();

        return services.ConfigureAllQuartzSchedulers(q => q.ScheduleJob<DrainOutboxJob>(
            trigger => trigger
                .WithIdentity("drain", "acme.outbox")
                .WithSimpleSchedule(TimeSpan.FromSeconds(30)),
            job => job.WithIdentity("drain", "acme.outbox")));
    }

    private sealed class OutboxMarker;
}
```
<!-- endSnippet -->

The app then needs one line:

<!-- snippet: sample_extend_libraries_app -->
```csharp title="Program.cs"
builder.AddQuartz();
builder.AddQuartzHostedService();

builder.Services.AddAcmeOutbox();
```
<!-- endSnippet -->

It does not matter which call comes first, how many schedulers there are, or what they are called. Your code runs once for each scheduler, as if it stood in that scheduler's `AddQuartz`. An app without a scheduler gets no error, and no jobs.

## Share a scheduler or bring your own {#choose}

| | Share the app's | Bring your own |
|---|---|---|
| Good for | A few jobs, such as cleaning up | Heavy work, or work that must start and stop on its own |
| Threads and store | The app's | Your own |
| Costs the app | Nothing | A second pool, and one more scheduler to watch |
| Register with | `ConfigureAllQuartzSchedulers` | `AddQuartz("acme.outbox", …)` |

:::caution[Never build a scheduler behind the app's back]
Do not use `QuartzSchedulerBuilder` in a library. The dashboard, the health checks and the host's shutdown cannot see such a scheduler. If two of them use the same tables, each one treats the other's running jobs as crashed.
:::

## Share the app's scheduler {#share}

**The app's choices win.** Your code runs after the app's own. If the app chose a job store or a thread pool, yours is ignored. Options are different: a value you set *replaces* the app's, so leave them alone.

**Guard against a second call.** Two calls of `AddAcmeOutbox()` would add everything twice. The marker class in the sample prevents that.

**With several schedulers, each one gets your job.** Let the app name one, and compare it with `SchedulerName`. It is the empty string for the scheduler without a name:

<!-- snippet: sample_extend_libraries_one_scheduler -->
```csharp
services.ConfigureAllQuartzSchedulers(q =>
{
    if (q.SchedulerName == schedulerName)
    {
        q.AddJobMiddleware<OutboxMiddleware>();
    }
});
```
<!-- endSnippet -->

Schedulers that the app reaches over HTTP, with `AddQuartzHttpClient`, are left out.

### Limit your share {#limit}

Put your triggers in an [execution group](../jobs/execution-groups.md), with `WithExecutionGroup("acme.outbox")` or `OneOffJobOptions.ExecutionGroup`. Then set how many may run at once:

<!-- snippet: sample_extend_libraries_limit -->
```csharp
services.ConfigureAllQuartzSchedulers(q => q.UseExecutionLimits(limits =>
    limits.ForGroup("acme.outbox", maxConcurrent: 4)));
```
<!-- endSnippet -->

A scheduler takes its limits from one place. If the app sets any limit itself, yours are ignored. Document the name of your group, so that the app can include it.

## Bring your own scheduler {#own-scheduler}

<!-- snippet: sample_extend_libraries_own_scheduler -->
```csharp
public static IServiceCollection AddAcmeOutboxScheduler(
    this IServiceCollection services,
    Action<IQuartzBuilder> configureStore)
{
    services.AddQuartz("acme.outbox", q =>
    {
        q.UseDefaultThreadPool(maxConcurrency: 4);
        q.AddQuartzHealthChecks();
        configureStore(q); // the app chooses the database
    });

    return services.AddQuartzHostedService("acme.outbox");
}
```
<!-- endSnippet -->

Choose a name that people recognize as yours: they see it in the dashboard, in logs and in the database. It must be unique in the app, and `Acme` and `acme` are the same name. Use the name to get the scheduler:

<!-- snippet: sample_extend_libraries_resolve -->
```csharp
public sealed class OutboxControl(
    [FromKeyedServices("acme.outbox")] IScheduler scheduler)
{
    public ValueTask Pause(CancellationToken cancellationToken)
    {
        return scheduler.Standby(cancellationToken);
    }
}
```
<!-- endSnippet -->

Tell your users what it brings:

- **Tables**, if it uses a database. Every row carries the scheduler's name, so it can share the app's tables. Do not call `ProvisionSchema()` for them: in production, the account often may not create tables.
- **One more scheduler** in the dashboard and the HTTP API.
- **A health check**, only because the sample asks for it.

### Start it at the right moment {#start}

If your scheduler must wait for a connection or a migration, set `AutoStart = false` for it, and call `Start()` when you are ready. [Run under a host](../configuration/hosting.md) shows how. Keep the hosted service: it also shuts the scheduler down. Until you start it, the health check reports *degraded*, not *unhealthy*.

If only one server may run it, see [Run under an external leader](../operations/leader-election.md).

## Offer settings {#settings}

Put your settings in an options class, and hand them to the part that needs them:

<!-- snippet: sample_extend_libraries_options -->
```csharp
services.AddQuartz("acme.outbox", q =>
    q.AddPlugin<AcmeOutboxPlugin, AcmeOutboxOptions>(options =>
    {
        options.DrainInterval = TimeSpan.FromSeconds(30);
        configure?.Invoke(options);
    }));
```
<!-- endSnippet -->

The plugin asks for `IOptions<AcmeOutboxOptions>` and gets the values of *its* scheduler. For jobs, listeners and stores, `q.ConfigureOptions<AcmeOutboxOptions>(…)` does the same.

The app can add values from a file: `services.Configure<AcmeOutboxOptions>("acme.outbox", section)`. The first argument is the scheduler's name.

## Name what you schedule {#keys}

Good names let you find, replace and cancel runs without keeping a list of your own:

- **The trigger's name is the one run**, taken from an id you already have, such as the message id.
- **The trigger's group is what the run belongs to**: a conversation, an order, a tenant.
- **The job says what runs.** One stored job for each job class is enough. Do not create one for each order.

<!-- snippet: sample_extend_libraries_runs -->
```csharp
public sealed record SendReminder(string ConversationId, string MessageId, string Text);

public sealed class Reminders(IScheduler scheduler)
{
    public async ValueTask Schedule(
        SendReminder reminder,
        TimeSpan delay,
        CancellationToken cancellationToken)
    {
        OneOffJobOptions options = new()
        {
            Name = reminder.MessageId,        // this one run
            Group = reminder.ConversationId,  // what it belongs to
            Replace = true
        };

        await scheduler.ScheduleJob<SendReminderJob, SendReminder>(
            reminder, delay, options, cancellationToken);
    }

    public ValueTask<List<TriggerKey>> CancelConversation(
        string conversationId,
        CancellationToken cancellationToken)
    {
        return scheduler.UnscheduleJobs(
            GroupMatcher<TriggerKey>.GroupEquals(conversationId),
            cancellationToken);
    }
}
```
<!-- endSnippet -->

With `Replace`, scheduling the same name again moves the run instead of failing. Canceling the group is one operation in the store, so nothing slips through between listing and deleting. It returns the keys that it removed.

Do not check, delete and then schedule: another server can act in between. For triggers you build yourself, `ScheduleJob` and `AddJob` take `ScheduleJobOptions.Replacing` and `AddJobOptions.Replacing`.

To find the stored job of a class, ask for `SchedulerConstants.ScheduledJobKey<SendReminderJob>()`.

### Treat the input as a message {#input}

Your job may run weeks later, with a newer version of your package. So:

- Put ids into the [input](../jobs/data.md), not whole objects.
- Add new members as optional ones. If you rename or remove a member, runs that are already stored break.

## Wrap jobs with middleware {#middleware}

To give each job a log scope, a tenant or a unit of work, use [middleware](../jobs/middleware.md):

<!-- snippet: sample_extend_libraries_middleware -->
```csharp
public sealed class OutboxMiddleware(IOutboxContext outbox) : IJobExecutionMiddleware
{
    public async ValueTask Invoke(
        IJobExecutionContext context,
        JobExecutionDelegate next,
        CancellationToken cancellationToken = default)
    {
        using (outbox.Begin(context.FireInstanceId))
        {
            await next(context, cancellationToken);
        }
    }
}
```
<!-- endSnippet -->

Register it with `q.AddJobMiddleware<OutboxMiddleware>()`. It always runs inside the middleware of the app. Its constructor takes singletons only. For anything else, take an `IServiceScopeFactory`.

Do not wrap jobs in a job of your own instead. Quartz then sees only the wrapper: its name is in the history, and `[DisallowConcurrentExecution]` and `[PersistJobDataAfterExecution]` on the real job have no effect.

## Leave retries and tracing to Quartz {#retries}

- **Retries:** give the trigger a [retry policy](../jobs/retries.md). It survives a restart. `RefireImmediately` is not a retry: it runs the job again at once, without a limit.
- **Tracing:** Quartz stores the trace that scheduled a run, and links the run to it. Do not add ids of your own for this. `PropagateTraceContext = false` turns it off for a scheduler. See [Traces, metrics and logs](../operations/telemetry.md).

## Join the app's transaction {#transaction}

To commit your rows and the schedule together, take the app's `DbTransaction` as a parameter and enlist it. [Schedule in your own transaction](../stores/transactions.md) has the code and the rules.

The app must set `AcceptEnlistedTransactions`, and enlisting fails without it. Do not set it for the app, because it changes how the store locks. Say in your readme that you need it.

### Enlist every call {#enlistment-source}

If your library manages the transactions, the scheduler can ask you for the current one (4.8 and later). Then nobody has to enlist, and calls from jobs take part too:

<!-- snippet: sample_extend_libraries_enlistment_source -->
```csharp
q.UsePersistentStore(store =>
{
    store.UseSqlServer(connectionString);
    store.ConfigureStore(options =>
    {
        options.AcceptEnlistedTransactions = true;
        options.EnlistmentSource = context =>
        {
            if (UnitOfWork.Current is not { } unit)
            {
                return null; // no transaction: the store uses its own
            }

            IDisposable enlistment =
                context.Scheduler.EnlistTransaction(unit.Transaction);

            // ends the enlistment after the commit, not after this call
            return unit.EndAfterCompletion(enlistment);
        };
    });
});
```
<!-- endSnippet -->

`UnitOfWork` stands for the class in which you keep the current transaction.

| Question | Answer |
|---|---|
| When is it called? | At each `IScheduler` call that reads or writes the store, also from jobs, listeners, the HTTP API and the dashboard |
| When not? | For `Start`, `Standby`, `Shutdown`, interrupts, limits and status. Never for the scheduler's own work |
| What if a transaction is enlisted already? | That one is used, and yours is not asked for |
| On which thread? | The caller's, before the first `await`. A `[ThreadStatic]` value can be read |
| What if it throws? | The caller gets the exception, and the store is not touched |
| Without `AcceptEnlistedTransactions`? | The scheduler cannot be built |

- **End the enlistment after the commit.** Quartz disposes what you return at the end of *each call*, before you commit. Disposing the enlistment wakes the scheduler, and it would not see the new trigger yet. The trigger could then run late, by up to `IdleWaitTime` (30 seconds). The sample avoids this. With a `TransactionScope` and `EnlistConnection`, it works by itself.
- **Start the scheduler outside a unit of work.** Otherwise the start can wait for a lock that your own transaction holds.
- **Build the scheduler before the first call** if you read a `[ThreadStatic]` value. The hosted service does that.
- **Await one call at a time** in a transaction.

## Support older versions of .NET {#older-dotnet}

Quartz 4 needs .NET 10. For older targets, reference Quartz 3 under a condition:

```xml nocheck title="Acme.Outbox.csproj"
<ItemGroup Condition="'$(TargetFramework)' == 'net10.0'">
  <PackageReference Include="Quartz" Version="4.0.0" />
</ItemGroup>

<ItemGroup Condition="'$(TargetFramework)' != 'net10.0'">
  <PackageReference Include="Quartz" Version="3.20.0" />
  <PackageReference Include="Quartz.Extensions.DependencyInjection" Version="3.20.0" />
  <PackageReference Include="Quartz.Extensions.Hosting" Version="3.20.0" />
</ItemGroup>
```

This works only while your public API is the same for all targets. If it shows types that changed, such as `IJobFactory`, publish a separate package for Quartz 4.

[Find a 3.x name](../upgrade/names.md) lists what changed. Two things are easy to miss:

- **A listener written for 3.x still compiles**, but its methods are not called. Quartz refuses it when you register it. See [Listeners, plugins and middleware](../upgrade/listeners.md).
- **The namespace `Quartz` has many new types**, such as `RetryPolicy` and `DataSourceOptions`. If one has the same name as yours, add an alias: `using RetryPolicy = Acme.Outbox.RetryPolicy;`.

## Next

- [Several schedulers in one process](../configuration/several-schedulers.md)
- [Write a plugin](plugins.md)
- [Wolverine](../integrations/wolverine.md): this advice, applied to a message bus
