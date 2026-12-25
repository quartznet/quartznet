using System.Text.Json.Serialization;

using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Hosting;

using Quartz.Impl.AdoJobStore;

namespace Quartz.Documentation.Samples.Configuration.NativeAot;

/// <summary>
/// Samples for docs/_content/docs/4.x/configuration/native-aot.md.
/// </summary>
/// <remarks>
/// SQLite is the driver these show because it is the one this project references. The factory of every
/// other driver is passed the same way.
/// </remarks>
public static class NativeAotSamples
{
    public static void Program(IHostApplicationBuilder builder, string connectionString)
    {
        #region sample_configuration_native_aot_program

        // Program.cs
        builder.AddQuartz(q =>
        {
            q.UsePersistentStore(store =>
            {
                store.UseSqlite(SqliteFactory.Instance, connectionString);
                store.ConfigureStore(options => options.StoreJobDataAsStrings = true);
            });

            q.AddJsonTypeInfoResolver(AppJsonContext.Default);

            q.ScheduleJob<BuildReport>(trigger => trigger
                .WithIdentity("build-report")
                .WithCronSchedule("0 0 2 * * ?")
                .UsingInput(new ReportRequest("Daily sales", ReportFormat.Pdf)));
        });

        #endregion
    }

    public static void RegisteredDataSource(IHostApplicationBuilder builder)
    {
        #region sample_configuration_native_aot_data_source

        builder.AddQuartz(q => q.UsePersistentStore(store =>
        {
            store.UseDriverDelegate<PostgreSQLDelegate>();
            store.UseDataSource(db =>
            {
                db.Provider = DataSourceOptions.Providers.Npgsql;
                db.UseRegisteredDataSource = true;
            });
        }));

        #endregion
    }

    public static void ATypeNamedElsewhere(IHostApplicationBuilder builder)
    {
        #region sample_configuration_native_aot_job_type

        builder.AddQuartz(q => q.AddJobType<BuildReport>());

        #endregion
    }
}

public sealed class BuildReport : IJob<ReportRequest>
{
    public ValueTask Execute(
        IJobExecutionContext context,
        ReportRequest input,
        CancellationToken cancellationToken = default) => default;
}

#region sample_configuration_native_aot_json_context

// AppJsonContext.cs
public enum ReportFormat { Csv, Pdf }

public sealed record ReportRequest(string Title, ReportFormat Format);

[JsonSerializable(typeof(ReportRequest))]
[JsonSerializable(typeof(ReportFormat))]
internal sealed partial class AppJsonContext : JsonSerializerContext;

#endregion
