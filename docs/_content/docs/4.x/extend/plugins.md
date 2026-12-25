---
title: Write a plugin
description: Run your own code when a scheduler is built, started and shut down.
---

Implement `ISchedulerPlugin`. Only `Initialize` is required. This plugin sends a message when the scheduler starts:

<!-- snippet: sample_extend_plugins_plugin -->
```csharp
public sealed class StartupReportOptions
{
    public string Title { get; set; } = "Scheduled jobs";
}

public sealed class StartupReportPlugin(
    IOptions<StartupReportOptions> options,
    IReportChannel channel) : ISchedulerPlugin
{
    private IScheduler? scheduler;

    public ValueTask Initialize(
        string pluginName,
        IScheduler scheduler,
        CancellationToken cancellationToken = default)
    {
        // too early to use the scheduler: keep it, or add listeners
        this.scheduler = scheduler;
        return ValueTask.CompletedTask;
    }

    public async ValueTask Start(CancellationToken cancellationToken = default)
    {
        bool exists = await scheduler!.Exists(
            new JobKey("nightly-report"), cancellationToken);

        await channel.Send(
            $"{options.Value.Title}: nightly report {(exists ? "ready" : "missing")}",
            cancellationToken);
    }
}
```
<!-- endSnippet -->

Give it an extension method, so that people can add it in one line:

<!-- snippet: sample_extend_plugins_extension -->
```csharp
public static IQuartzBuilder UseStartupReport(
    this IQuartzBuilder builder,
    Action<StartupReportOptions>? configure = null)
{
    builder.Services.AddHttpClient<IReportChannel, ChatChannel>();

    return builder.AddPlugin<StartupReportPlugin, StartupReportOptions>(
        configure,
        name: "startupReport");
}
```
<!-- endSnippet -->

<!-- snippet: sample_extend_plugins_use -->
```csharp title="Program.cs"
builder.AddQuartz(q => q.UseStartupReport(options => options.Title = "Orders"));
```
<!-- endSnippet -->

`AddPlugin<TPlugin, TOptions>` gives the plugin the options of its own scheduler, so two schedulers can use it with different values. Ask for `IOptionsMonitor<T>` instead of `IOptions<T>` to follow changes. Without options, use `AddPlugin<TPlugin>()`, or pass a function that creates the plugin.

## When it is called {#lifecycle}

| Method | Called | Use it to |
|---|---|---|
| `Initialize` | Once, when the scheduler is built. Its store is not ready yet | Keep the scheduler, add listeners |
| `Start` | On the first start, before any job runs. Plugins start in the order you added them | Schedule jobs, start a timer |
| `Shutdown` | Once, also if `Start` failed or never ran | Release what you hold |

- **A failed `Start` is repeated.** If it throws, the scheduler does not start, and the next start calls it again. Undo what you did before you throw (4.10.1 and later). Plugins that had already started are not started again.
- **Standby does not count.** After `Standby()`, `Start` is not called again.
- **A shutdown cancels the token of a running `Start`** and waits for it to return. Pass the token on.

:::caution[Keep the name]
The name identifies the plugin. Some plugins store jobs under it, and `quartz.plugin.<name>.*` settings find the plugin by it. If you leave it out, it is the name of the class, so renaming the class changes it.
:::

## Next

- [Built-in plugins](../integrations/plugins.md)
- [Listeners](../jobs/listeners.md): follow single runs
- [Use Quartz inside a library](libraries.md)
