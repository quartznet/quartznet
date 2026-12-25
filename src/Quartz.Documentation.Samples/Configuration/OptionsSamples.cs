using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Quartz.Documentation.Samples.Configuration;

/// <summary>
/// Samples for the pages under docs/_content/docs/4.x/reference/configuration/ and for
/// docs/_content/docs/4.x/reference/property-keys.md.
/// </summary>
public static class OptionsSamples
{
    public static void OneOption(IHostApplicationBuilder builder)
    {
        #region sample_reference_configuration_one_option

        builder.AddQuartz(q => q.ConfigureScheduler(options => options.MaxBatchSize = 5));

        #endregion
    }

    public static void Store(IHostApplicationBuilder builder, string connectionString)
    {
        #region sample_reference_configuration_database_store

        builder.AddQuartz(q => q.UsePersistentStore(store =>
        {
            store.UseSqlServer(connectionString);

            store.ConfigureStore(options =>
            {
                options.StoreJobDataAsStrings = true;
                options.CommandTimeout = TimeSpan.FromSeconds(20);
            });

            store.UseClustering(cluster =>
                cluster.CheckinMisfireThreshold = TimeSpan.FromSeconds(20));
        }));

        #endregion
    }

    public static void ConnectionString(IHostApplicationBuilder builder)
    {
        #region sample_configuration_json_connection_string

        builder.AddQuartz(q => q.UsePersistentStore(store =>
            store.UseSqlServer(db => db.ConnectionStringName = "Quartz")));

        #endregion
    }

    public static void Properties(
        IServiceCollection services,
        System.Collections.Specialized.NameValueCollection properties)
    {
        #region sample_reference_property_keys_bag

        services.AddQuartz(properties, q => q.AddDeclaredJobs());

        #endregion
    }
}
