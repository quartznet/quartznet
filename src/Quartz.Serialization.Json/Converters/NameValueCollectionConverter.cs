using System;
using System.Collections.Specialized;
using System.Globalization;
using System.Numerics;

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

using Quartz.Impl.AdoJobStore;

namespace Quartz.Converters;

/// <summary>
/// Custom converter for (de)serializing <see cref="NameValueCollection" />.
/// </summary>
/// <remarks>
/// The reader is the strings-mode job data reader, and <c>StoredProperties</c> in Quartz holds the rules it
/// shares with <c>Quartz.Serialization.SystemTextJson</c>'s twin: a number or a boolean is read as its
/// string, a map the store wrote typed is read typed, and a value with no string form fails naming the
/// setting.
/// </remarks>
public class NameValueCollectionConverter : JsonConverter
{
    private const string ArrayWithStructure = "an array that holds an object or an array";

    public override void WriteJson(JsonWriter writer, object? value, JsonSerializer serializer)
    {
        var collection = value as NameValueCollection;
        if (collection == null)
        {
            return;
        }

        writer.WriteStartObject();
        foreach (var key in collection.AllKeys)
        {
            writer.WritePropertyName(key);
            writer.WriteValue(collection.Get(key));
        }

        writer.WriteEndObject();
    }

    public override object ReadJson(JsonReader reader, Type objectType, object? existingValue, JsonSerializer serializer)
    {
        if (reader.TokenType == JsonToken.Null)
        {
            // No map, as the built-in serializer answers a JSON null. The signature is public API and says
            // object, so it stays as it is.
            return null!;
        }

        if (reader.TokenType != JsonToken.StartObject)
        {
            throw new JsonSerializationException(StoredProperties.NotAnObject(reader.TokenType.ToString()));
        }

        StoredProperties properties = new StoredProperties(message => new JsonSerializationException(message));
        while (reader.Read() && reader.TokenType == JsonToken.PropertyName)
        {
            string key = (string) reader.Value!;
            reader.Read();
            switch (reader.TokenType)
            {
                case JsonToken.String:
                    properties.Add(key, (string) reader.Value!);
                    break;
                case JsonToken.Null:
                    properties.Add(key, value: null);
                    break;
                case JsonToken.Date:
                    // A string that looks like a timestamp, which the serializer's date parsing has read as one.
                    // It is rendered as this reader has always rendered it; the setting-off reader hands back
                    // the parsed value, and so does the typed answer of a map the store wrote typed.
                    properties.AddText(key, DateText(reader.Value), reader.Value);
                    break;
                case JsonToken.StartObject:
                    JObject entry = StringKeyDirtyFlagMapConverter.LoadObject(reader);
                    properties.AddStructure(key, "an object", () => StringKeyDirtyFlagMapConverter.ReadObject(entry, serializer));
                    break;
                case JsonToken.StartArray:
                    ReadArray(reader, key, properties);
                    break;
                default:
                    // The typed value is the token's own, which is what the setting-off reader reads.
                    properties.AddConverted(key, Text(reader), reader.Value!);
                    break;
            }
        }

        return properties.Complete();
    }

    public override bool CanConvert(Type objectType)
    {
        // The reader hands back StoredProperties, and a write picks its converter by the value's runtime
        // type: without it here, a collection this converter read is written as the array of its keys. An
        // exact match, not IsAssignableFrom: an application's own subclass would be read as a
        // StoredProperties it cannot be cast to.
        return objectType == typeof(NameValueCollection) || objectType == typeof(StoredProperties);
    }

    /// <summary>
    /// An array of scalars as the values of one key, which <see cref="NameValueCollection" /> joins with a
    /// comma.
    /// </summary>
    private static void ReadArray(JsonReader reader, string key, StoredProperties properties)
    {
        bool empty = true;
        while (reader.Read() && reader.TokenType != JsonToken.EndArray)
        {
            empty = false;
            switch (reader.TokenType)
            {
                case JsonToken.String:
                    properties.Add(key, (string) reader.Value!);
                    break;
                case JsonToken.Null:
                    properties.Add(key, value: null);
                    break;
                case JsonToken.Date:
                    properties.Add(key, DateText(reader.Value));
                    break;
                case JsonToken.StartObject:
                case JsonToken.StartArray:
                    reader.Skip();
                    properties.AddStructure(key, ArrayWithStructure, typedValue: null);
                    break;
                default:
                    properties.AddConvertedElement(key, Text(reader));
                    break;
            }
        }

        if (empty)
        {
            properties.Add(key, string.Empty);
        }
    }

    /// <summary>
    /// The text of a timestamp-looking string the serializer has parsed, as this reader has always rendered
    /// it: the round-trip format.
    /// </summary>
    private static string? DateText(object? value)
    {
        return value switch
        {
            DateTimeOffset dto => dto.ToString("O"),
            DateTime dt => dt.ToString("O"),
            _ => value?.ToString()
        };
    }

    private static string Text(JsonReader reader)
    {
        return reader.Value switch
        {
            bool value => StoredProperties.Format(value),
            long integer => StoredProperties.Format(integer),

            // Past a long, Json.NET reads a BigInteger. The built-in reader reads such a number as a
            // double, rounded to nearest; a cast would truncate, so the text is parsed the same way.
            BigInteger big => StoredProperties.Format(double.Parse(big.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture)),
            _ => StoredProperties.Format(Convert.ToDouble(reader.Value, CultureInfo.InvariantCulture))
        };
    }
}
