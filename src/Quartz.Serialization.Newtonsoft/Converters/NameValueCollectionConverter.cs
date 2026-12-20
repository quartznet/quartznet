using System.Collections.Specialized;
using System.Globalization;
using System.Numerics;

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

using Quartz.Serialization.SystemTextJson;

namespace Quartz.Serialization.Newtonsoft;

/// <summary>
/// Custom converter for (de)serializing <see cref="NameValueCollection" />.
/// </summary>
/// <remarks>
/// The reader is the strings-mode job data reader, and <see cref="StoredProperties" /> holds the rules it
/// shares with the built-in serializer's twin: a number or a boolean is read as its string, a map the store
/// wrote typed is read typed, and a value with no string form fails naming the setting.
/// </remarks>
internal sealed class NameValueCollectionConverter : JsonConverter
{
    private const string ArrayWithStructure = "an array that holds an object or an array";

    public override void WriteJson(JsonWriter writer, object? value, JsonSerializer serializer)
    {
        if (value is not NameValueCollection collection)
        {
            return;
        }

        writer.WriteStartObject();
        foreach (var key in collection.AllKeys)
        {
            if (key is null)
            {
                continue;
            }
            writer.WritePropertyName(key);
            writer.WriteValue(collection.Get(key));
        }

        writer.WriteEndObject();
    }

    public override object? ReadJson(JsonReader reader, Type objectType, object? existingValue, JsonSerializer serializer)
    {
        if (reader.TokenType == JsonToken.Null)
        {
            return null;
        }

        if (reader.TokenType != JsonToken.StartObject)
        {
            throw StoredProperties.NotAnObject(reader.TokenType.ToString());
        }

        // A string is the string that was stored. The serializer parses one that looks like a timestamp
        // into a DateTimeOffset, which would come back reformatted, with the reading machine's offset
        // when the text carried none; the built-in serializer hands the text back, and so does this. A map
        // the store wrote typed keeps its timestamps as text too, as the built-in serializer's typed reader does.
        DateParseHandling previous = reader.DateParseHandling;
        reader.DateParseHandling = DateParseHandling.None;
        try
        {
            StoredProperties properties = new();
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
                    case JsonToken.StartObject:
                        JObject entry = JObject.Load(reader);
                        properties.AddStructure(key, "an object", () => JobDataValues.ReadObject(entry, serializer));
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
        finally
        {
            reader.DateParseHandling = previous;
        }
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
