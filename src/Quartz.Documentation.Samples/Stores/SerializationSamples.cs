using System.Text.Json.Serialization;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

using Quartz.Serialization.SystemTextJson;

namespace Quartz.Documentation.Samples.Stores;

/// <summary>
/// Samples for docs/_content/docs/4.x/stores/serialization.md.
/// </summary>
public static partial class SerializationSamples
{
    public static void Strings(IHostApplicationBuilder builder, string connectionString)
    {
        #region sample_stores_serialization_strings

        builder.AddQuartz(q => q.UsePersistentStore(store =>
        {
            store.UsePostgres(connectionString);
            store.ConfigureStore(options => options.StoreJobDataAsStrings = true);
        }));

        #endregion
    }

    public static void OwnTypes(IQuartzBuilder q)
    {
        #region sample_stores_serialization_own_type

        q.AddJsonTypeInfoResolver(JobJsonContext.Default);

        #endregion
    }

    #region sample_stores_serialization_context

    public sealed record ReportOptions(string Format, int Copies);

    [JsonSerializable(typeof(ReportOptions))]
    internal sealed partial class JobJsonContext : JsonSerializerContext;

    #endregion

    public static void CustomTypes(IHostApplicationBuilder builder)
    {
        #region sample_stores_serialization_custom_types

        builder.Services.AddSingleton(new SystemTextJsonSerializerRegistry()
            .AddCalendarSerializer<CustomCalendar>(new CustomCalendarSerializer())
            .AddTriggerSerializer<CustomTrigger>(new CustomTriggerSerializer()));

        #endregion
    }

    public static void Newtonsoft(IPersistentStoreBuilder store)
    {
        #region sample_stores_serialization_newtonsoft

        store.UseNewtonsoftJsonSerializer(json =>
            json.AddJobDataValueType<ReportOptions>());

        #endregion
    }
}
