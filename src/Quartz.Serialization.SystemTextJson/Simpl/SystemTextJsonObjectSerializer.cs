using System;
using System.Text;
using System.Text.Json;

using Quartz.Converters;
using Quartz.Serialization.SystemTextJson;
using Quartz.Spi;
using Quartz.Triggers;

namespace Quartz.Simpl;

/// <summary>
/// Default object serialization strategy that uses <see cref="JsonSerializer" /> under the hood.
/// </summary>
/// <author>Marko Lahma</author>
public class SystemTextJsonObjectSerializer : IObjectSerializer
{
    private JsonSerializerOptions options = null!;

    public void Initialize()
    {
        options = CreateSerializerOptions();
    }

    protected virtual JsonSerializerOptions CreateSerializerOptions()
    {
        return new JsonSerializerOptions().AddQuartzConverters(newtonsoftCompatibilityMode: true);
    }

    /// <summary>
    /// Serializes given object as bytes
    /// that can be stored to permanent stores.
    /// </summary>
    /// <param name="obj">Object to serialize.</param>
    public byte[] Serialize<T>(T obj) where T : class
    {
        if (options is null)
        {
            throw new InvalidOperationException("The serializer hasn't been initialized, did you forget to call Initialize()?");
        }

        return JsonSerializer.SerializeToUtf8Bytes<object>(obj, options);
    }

    /// <summary>
    /// Deserializes object from byte array presentation.
    /// </summary>
    /// <param name="data">Data to deserialize object from.</param>
    public T? DeSerialize<T>(byte[] data) where T : class
    {
        if (options is null)
        {
            throw new InvalidOperationException("The serializer hasn't been initialized, did you forget to call Initialize()?");
        }

        try
        {
            return JsonSerializer.Deserialize<T?>(data, options);
        }
        // Quartz's exception comes from Quartz's own converters; System.Text.Json's comes from the
        // reader, which rejects a payload whose very first token is malformed before any converter is
        // reached. Both are the same failure to a caller, and both have to arrive as Quartz's type.
        catch (Exception e) when (e is JsonSerializationException or JsonException)
        {
            // The job store puts the message into its own, and the dashboard shows that one to its readers. Job data
            // can hold secrets, so only the inner exception quotes it, for the log.
            string json = Encoding.UTF8.GetString(data);
            throw new JsonSerializationException(
                "The stored JSON could not be deserialized, and the inner exception quotes it",
                new JsonSerializationException($"Could not deserialize JSON: {json}", e));
        }
    }

    public static void AddTriggerSerializer<TTrigger>(ITriggerSerializer serializer) where TTrigger : ITrigger
    {
        TriggerConverter.AddTriggerSerializer<TTrigger>(serializer);
    }

    public static void AddCalendarSerializer<TCalendar>(ICalendarSerializer serializer) where TCalendar : ICalendar
    {
        CalendarConverter.AddSerializer<TCalendar>(serializer);
    }
}