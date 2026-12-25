using Microsoft.Extensions.Hosting;

namespace Quartz.Documentation.Samples.Stores;

/// <summary>
/// Samples for docs/_content/docs/4.x/stores/index.md and stores/database.md.
/// </summary>
public static class DatabaseSamples
{
    public static void InMemory(IHostApplicationBuilder builder)
    {
        #region sample_stores_index_in_memory

        builder.AddQuartz(q => q.UseInMemoryStore(options =>
            options.MisfireThreshold = TimeSpan.FromSeconds(30)));

        #endregion
    }

    public static void Recommended(IHostApplicationBuilder builder, string connectionString)
    {
        #region sample_stores_database_recommended

        // Program.cs
        builder.AddQuartz(q =>
        {
            q.ConfigureScheduler(options => options.InstanceName = "orders");

            q.UsePersistentStore(store =>
            {
                store.UsePostgres(connectionString);
                store.ConfigureStore(options => options.StoreJobDataAsStrings = true);
                store.UseClustering();
                store.UseExecutionHistory();

                if (builder.Environment.IsDevelopment())
                {
                    store.ProvisionSchema();
                }
            });
        });

        builder.AddQuartzHostedService(options => options.WaitForJobsToComplete = true);

        #endregion
    }

    public static void SqlServer(IPersistentStoreBuilder store, string connectionString)
    {
        #region sample_stores_database_sqlserver

        store.UseSqlServer(connectionString);

        #endregion
    }

    public static void Postgres(IPersistentStoreBuilder store, string connectionString)
    {
        #region sample_stores_database_postgres

        store.UsePostgres(connectionString);

        #endregion
    }

    public static void MySql(IPersistentStoreBuilder store, string connectionString)
    {
        #region sample_stores_database_mysql

        store.UseMySqlConnector(connectionString);

        #endregion
    }

    public static void Oracle(IPersistentStoreBuilder store, string connectionString)
    {
        #region sample_stores_database_oracle

        store.UseOracle(connectionString);

        #endregion
    }

    public static void Sqlite(IPersistentStoreBuilder store)
    {
        #region sample_stores_database_sqlite

        store.UseSqlite("Data Source=quartz.db");

        #endregion
    }

    public static void Firebird(IPersistentStoreBuilder store, string connectionString)
    {
        #region sample_stores_database_firebird

        store.UseFirebird(connectionString);

        #endregion
    }

    public static void Prefix(IPersistentStoreBuilder store)
    {
        #region sample_stores_database_prefix

        store.ConfigureStore(options => options.TablePrefix = "quartz.QRTZ_");

        #endregion
    }
}
