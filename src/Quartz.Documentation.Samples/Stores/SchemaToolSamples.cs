using JasperFx;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Quartz.Documentation.Samples.Stores;

/// <summary>
/// Samples for docs/_content/docs/4.x/stores/ef-core.md, stores/weasel.md and stores/redis-locks.md.
/// </summary>
public static class SchemaToolSamples
{
    public static void EfCorePrefix(IHostApplicationBuilder builder, string connectionString)
    {
        #region sample_stores_efcore_store

        builder.AddQuartz(q => q.UsePersistentStore(store =>
        {
            store.UseSqlServer(connectionString);
            store.ConfigureStore(options => options.TablePrefix = "quartz.QRTZ_");
        }));

        #endregion
    }

    public static async Task<int> Weasel(string[] args, string connectionString)
    {
        #region sample_stores_weasel_setup

        // Program.cs
        HostApplicationBuilder builder = Host.CreateApplicationBuilder(args);

        builder.AddQuartz(q => q.UsePersistentStore(store =>
        {
            store.UsePostgres(connectionString);
            store.UseWeaselForPostgres();
        }));
        builder.AddQuartzHostedService(options => options.WaitForJobsToComplete = true);

        IHost host = builder.Build();

        // Adds the commands db-apply, db-assert, db-patch and resources
        return await host.RunJasperFxCommands(args);

        #endregion
    }

    public static void WeaselInProduction(IHostApplicationBuilder builder)
    {
        #region sample_stores_weasel_production

        builder.Services.AddJasperFx(options =>
            options.Production.ResourceAutoCreate = AutoCreate.None);

        #endregion
    }

    public static void WeaselOptions(IPersistentStoreBuilder store)
    {
        #region sample_stores_weasel_options

        store.ConfigureStore(options => options.TablePrefix = "quartz.qrtz_");
        store.UseWeaselForPostgres(weasel => weasel.LockTimeout = TimeSpan.FromMinutes(5));

        #endregion
    }

    public static void Redis(IHostApplicationBuilder builder, string connectionString)
    {
        #region sample_stores_redis_setup

        builder.AddQuartz(q => q.UsePersistentStore(store =>
        {
            store.UseSqlServer(connectionString);
            store.UseClustering();
            store.UseRedisLockHandler(redis =>
                redis.RedisConfiguration = "redis-server:6379");
        }));

        #endregion
    }
}
