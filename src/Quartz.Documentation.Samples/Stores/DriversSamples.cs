using System.Data.Common;

using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Hosting;

using Quartz.Impl.AdoJobStore.Common;

namespace Quartz.Documentation.Samples.Stores;

/// <summary>
/// Samples for docs/_content/docs/4.x/stores/drivers.md.
/// </summary>
public static class DriversSamples
{
    public static void ConnectionStringName(IPersistentStoreBuilder store)
    {
        #region sample_stores_drivers_connection_string_name

        store.UseSqlServer(db => db.ConnectionStringName = "Scheduler");

        #endregion
    }

    public static void Registered(IPersistentStoreBuilder store)
    {
        #region sample_stores_drivers_registered

        store.UsePostgres(db => db.UseRegisteredDataSource = true);

        #endregion
    }

    public static void Keyed(IPersistentStoreBuilder store)
    {
        #region sample_stores_drivers_keyed

        store.UsePostgres(db => db.DataSourceServiceKey = "scheduler");

        #endregion
    }

    public static void Factory(IPersistentStoreBuilder store, string connectionString)
    {
        #region sample_stores_drivers_factory

        store.UseSqlite(SqliteFactory.Instance, connectionString);

        #endregion
    }

    public static void Described(
        IPersistentStoreBuilder store,
        DbProviderFactory acmeFactory,
        string connectionString)
    {
        #region sample_stores_drivers_described

        store.UseGenericDatabase(acmeFactory, connectionString, new DbMetadata
        {
            ProductName = "Acme Database",
            ParameterNamePrefix = "@",
            UseParameterNamePrefixInParameterCollection = true,
            BindByName = true,
        });

        #endregion
    }

    public static void Provider(IHostApplicationBuilder builder, string connectionString)
    {
        #region sample_stores_drivers_provider

        builder.AddQuartz(q => q.UsePersistentStore(store =>
        {
            store.UseSqlServer(connectionString);               // the SQL dialect
            store.UseConnectionProvider<RotatingDbProvider>();  // the connections
        }));

        #endregion
    }
}

internal sealed class RotatingDbProvider : IDbProvider
{
    public string ConnectionString => "";

    public DbMetadata Metadata => new();

    public DbCommand CreateCommand() => null!;

    public DbConnection CreateConnection() => null!;

    public void Shutdown()
    {
    }
}
