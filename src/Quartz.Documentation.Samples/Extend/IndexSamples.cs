using Microsoft.Extensions.Hosting;

using static Quartz.Documentation.Samples.Extend.LibrariesSamples;
using static Quartz.Documentation.Samples.Extend.LockHandlerSamples;
using static Quartz.Documentation.Samples.Extend.PluginsSamples;

namespace Quartz.Documentation.Samples.Extend;

/// <summary>
/// Samples for docs/_content/docs/4.x/extend/index.md.
/// </summary>
public static class IndexSamples
{
    public static void Register(IHostApplicationBuilder builder, string connectionString)
    {
        #region sample_extend_index_register

        // Program.cs
        builder.AddQuartz(q =>
        {
            q.AddJobMiddleware<OutboxMiddleware>();
            q.AddPlugin<StartupReportPlugin>();

            q.UsePersistentStore(store =>
            {
                store.UseSqlServer(connectionString);
                store.UseLockHandler<LeaseLockHandler>();
            });
        });

        #endregion
    }
}
