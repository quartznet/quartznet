using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

using Newtonsoft.Json;

using Quartz.Converters;
using Quartz.Serialization.Json.Triggers;
using Quartz.Spi;

namespace Quartz.Simpl;

/// <summary>
/// Default object serialization strategy that uses <see cref="JsonSerializer" /> 
/// under the hood.
/// </summary>
/// <author>Marko Lahma</author>
public class JsonObjectSerializer : IObjectSerializer
{
    private JsonSerializer serializer = null!;

    public void Initialize()
    {
        serializer = JsonSerializer.Create(CreateSerializerSettings());
    }

    public bool RegisterTriggerConverters { get; set; }

    protected virtual JsonSerializerSettings CreateSerializerSettings()
    {
        var settings = new JsonSerializerSettings
        {
            Converters = new List<JsonConverter>
            {
                new NameValueCollectionConverter(),
                new StringKeyDirtyFlagMapConverter(),
                new CronExpressionConverter(),
                new CalendarConverter()
            },
            ConstructorHandling = ConstructorHandling.AllowNonPublicDefaultConstructor,
            TypeNameHandling = TypeNameHandling.Auto,
            ContractResolver = new QuartzContractResolver(),
            NullValueHandling = NullValueHandling.Ignore,
            DateParseHandling = DateParseHandling.DateTimeOffset
        };

        if (RegisterTriggerConverters)
        {
            settings.Converters.Add(new TriggerConverter());
        }

        return settings;
    }

    /// <summary>
    /// Serializes given object as bytes 
    /// that can be stored to permanent stores.
    /// </summary>
    /// <param name="obj">Object to serialize.</param>
    public byte[] Serialize<T>(T obj) where T : class
    {
        if (serializer is null)
        {
            throw new InvalidOperationException("The serializer hasn't been initialized, did you forget to call Initialize()?");
        }
            
        using var ms = new MemoryStream();
        using (var sw = new StreamWriter(ms))
        {
            serializer.Serialize(sw, obj, typeof(object));
        }

        return ms.ToArray();
    }

    /// <summary>
    /// Deserializes object from byte array presentation.
    /// </summary>
    /// <param name="obj">Data to deserialize object from.</param>
    public T? DeSerialize<T>(byte[] obj) where T : class
    {
        if (serializer is null)
        {
            throw new InvalidOperationException("The serializer hasn't been initialized, did you forget to call Initialize()?");
        }
            
        try
        {
            using var ms = new MemoryStream(obj);
            using var sr = new StreamReader(ms);
            return (T?) serializer.Deserialize(sr, typeof(T));
        }
        // JsonReaderException is not a kind of JsonSerializationException, and quotes a value it cannot convert
        catch (JsonException e) when (e is JsonSerializationException or JsonReaderException)
        {
            // The job store puts the message into its own, and the dashboard shows that one to its readers. Job data
            // can hold secrets, so only the inner exception quotes it, for the log.
            const string Message = "The stored JSON could not be deserialized, and the inner exception quotes it";
            var quoting = new JsonSerializationException("could not deserialize JSON: " + Encoding.UTF8.GetString(obj), e);
            if (e is JsonReaderException reader)
            {
                throw new JsonReaderException(Message, reader.Path ?? "", reader.LineNumber, reader.LinePosition, quoting);
            }

            throw new JsonSerializationException(Message, quoting);
        }
    }

    public static void AddCalendarSerializer<TCalendar>(ICalendarSerializer serializer)
    {
        CalendarConverter.AddCalendarConverter<TCalendar>(serializer);
    }

    public static void AddTriggerSerializer<TTrigger>(ITriggerSerializer serializer) where TTrigger : ITrigger
    {
        TriggerConverter.AddTriggerSerializer<TTrigger>(serializer);
    }
}