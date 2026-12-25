using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

using Quartz.Extensibility;

namespace Quartz.Documentation.Samples.Extend;

/// <summary>
/// Samples for docs/_content/docs/4.x/extend/plugins.md.
/// </summary>
public static class PluginsSamples
{
    #region sample_extend_plugins_plugin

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

    #endregion

    #region sample_extend_plugins_extension

    public static IQuartzBuilder UseStartupReport(
        this IQuartzBuilder builder,
        Action<StartupReportOptions>? configure = null)
    {
        builder.Services.AddHttpClient<IReportChannel, ChatChannel>();

        return builder.AddPlugin<StartupReportPlugin, StartupReportOptions>(
            configure,
            name: "startupReport");
    }

    #endregion

    public static void Use(IHostApplicationBuilder builder)
    {
        #region sample_extend_plugins_use

        // Program.cs
        builder.AddQuartz(q => q.UseStartupReport(options => options.Title = "Orders"));

        #endregion
    }

    public interface IReportChannel
    {
        ValueTask Send(string text, CancellationToken cancellationToken);
    }

    public sealed class ChatChannel(HttpClient client) : IReportChannel
    {
        public async ValueTask Send(string text, CancellationToken cancellationToken)
        {
            using StringContent content = new(text);
            await client.PostAsync("https://chat.example.com/hook", content, cancellationToken);
        }
    }
}
