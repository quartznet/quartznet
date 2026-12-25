using Microsoft.Extensions.Hosting;

namespace Quartz.Documentation.Samples.Operations;

/// <summary>
/// Samples for docs/_content/docs/4.x/operations/timeouts.md and stale-locks.md.
/// </summary>
public static class StoreTimeoutSamples
{
    public static void Timeouts(IHostApplicationBuilder builder, string connectionString)
    {
        builder.AddQuartz(q =>
        {
            #region sample_operations_timeouts_command

            q.UsePersistentStore(store =>
            {
                store.UseSqlServer(connectionString);
                store.UseClustering();
                store.ConfigureStore(options =>
                {
                    options.StoreJobDataAsStrings = true;
                    options.CommandTimeout = TimeSpan.FromSeconds(15);
                });
            });

            #endregion
        });
    }

    public static void Transient(IHostApplicationBuilder builder, string connectionString)
    {
        builder.AddQuartz(q => q.UsePersistentStore(store =>
        {
            store.UseSqlServer(connectionString);

            #region sample_operations_timeouts_transient

            store.ConfigureStore(options => options.IsTransient = exception =>
                exception.GetBaseException() is IOException);

            #endregion
        }));
    }

    public static void OracleLockWait(IHostApplicationBuilder builder, string connectionString)
    {
        builder.AddQuartz(q => q.UsePersistentStore(store =>
        {
            #region sample_operations_stale_locks_oracle

            store.UseOracle(connectionString);
            store.ConfigureStore(options =>
            {
                options.CommandTimeout = TimeSpan.FromSeconds(30);

                // {0} is the table prefix. The driver's parameter prefix replaces the @.
                options.SelectWithLockSql =
                    "SELECT * FROM {0}LOCKS WHERE SCHED_NAME = @schedulerName "
                    + "AND LOCK_NAME = @lockName FOR UPDATE WAIT 20";
            });

            #endregion
        }));
    }
}
