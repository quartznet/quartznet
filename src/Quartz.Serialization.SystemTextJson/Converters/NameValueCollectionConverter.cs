using System;
using System.Collections.Specialized;
using System.Text.Json;
using System.Text.Json.Serialization;

using Quartz.Impl.AdoJobStore;
using Quartz.Util;

namespace Quartz.Converters;

/// <summary>
/// Custom converter for (de)serializing <see cref="NameValueCollection" />.
/// </summary>
/// <remarks>
/// The reader is the strings-mode job data reader, and <see cref="StoredProperties" /> holds the rules it
/// shares with <c>Quartz.Serialization.Json</c>'s twin: a number or a boolean is read as its string,
/// a map the store wrote typed is read typed, and a value with no string form fails naming the setting.
/// </remarks>
internal sealed class NameValueCollectionConverter : JsonConverter<NameValueCollection>
{
    private const string ArrayWithStructure = "an array that holds an object or an array";

    /// <remarks>
    /// The reader hands back <see cref="StoredProperties" />, and <c>SystemTextJsonObjectSerializer</c> writes
    /// a value as <see cref="object" />, so the converter is picked by the runtime type: without it here, a
    /// collection this converter read is written as the array of its keys. An exact match, not
    /// <see cref="Type.IsAssignableFrom" />: an application's own subclass would be read as a
    /// <see cref="StoredProperties" /> it cannot be cast to.
    /// </remarks>
    public override bool CanConvert(Type typeToConvert)
    {
        return typeToConvert == typeof(NameValueCollection) || typeToConvert == typeof(StoredProperties);
    }

    public override void Write(Utf8JsonWriter writer, NameValueCollection value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        foreach (string? key in value.AllKeys)
        {
            if (key is null)
            {
                continue;
            }
            writer.WriteString(key, value.Get(key));
        }
        writer.WriteEndObject();
    }

    public override NameValueCollection Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            throw new JsonSerializationException(StoredProperties.NotAnObject(reader.TokenType.ToString()));
        }

        StoredProperties properties = new StoredProperties(message => new JsonSerializationException(message));

        // System.Text.Json hands a converter the whole value, so the reader meets the map's own
        // EndObject before it runs out.
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            string key = reader.GetString()!;
            reader.Read();
            switch (reader.TokenType)
            {
                case JsonTokenType.String:
                    properties.Add(key, reader.GetString());
                    break;
                case JsonTokenType.Null:
                    properties.Add(key, value: null);
                    break;
                case JsonTokenType.StartObject:
                    JsonElement entry = JsonElement.ParseValue(ref reader);
                    properties.AddStructure(key, "an object", () => Utf8JsonWriterExtensions.ReadJobDataValue(entry, options));
                    break;
                case JsonTokenType.StartArray:
                    ReadArray(ref reader, key, properties);
                    break;
                default:
                    // The typed value is what the setting-off reader answers for the token.
                    (string text, object typed) = ReadScalar(ref reader);
                    properties.AddConverted(key, text, typed);
                    break;
            }
        }

        return properties.Complete();
    }

    /// <summary>
    /// An array of scalars as the values of one key, which <see cref="NameValueCollection" /> joins with a
    /// comma.
    /// </summary>
    private static void ReadArray(ref Utf8JsonReader reader, string key, StoredProperties properties)
    {
        bool empty = true;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            empty = false;
            switch (reader.TokenType)
            {
                case JsonTokenType.String:
                    properties.Add(key, reader.GetString());
                    break;
                case JsonTokenType.Null:
                    properties.Add(key, value: null);
                    break;
                case JsonTokenType.StartObject:
                case JsonTokenType.StartArray:
                    JsonElement.ParseValue(ref reader);
                    properties.AddStructure(key, ArrayWithStructure, typedValue: null);
                    break;
                default:
                    properties.AddConvertedElement(key, ReadScalar(ref reader).Text);
                    break;
            }
        }

        if (empty)
        {
            properties.Add(key, string.Empty);
        }
    }

    /// <summary>
    /// A number or a boolean as its text and as the value <c>GetJobDataMap</c>, the setting-off reader,
    /// reads it as: an int, a long or a double, or a bool.
    /// </summary>
    private static (string Text, object Typed) ReadScalar(ref Utf8JsonReader reader)
    {
        if (reader.TokenType is JsonTokenType.True or JsonTokenType.False)
        {
            bool value = reader.TokenType == JsonTokenType.True;
            return (StoredProperties.Format(value), value);
        }

        if (reader.TryGetInt64(out long integer))
        {
            return (StoredProperties.Format(integer), integer is >= int.MinValue and <= int.MaxValue ? (object) (int) integer : integer);
        }

        double number = reader.GetDouble();
        return (StoredProperties.Format(number), number);
    }
}
