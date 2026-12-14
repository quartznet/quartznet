using System.Collections.Specialized;
using System.Globalization;
using System.Numerics;

using Newtonsoft.Json;

using Quartz.Serialization.SystemTextJson;

namespace Quartz.Serialization.Newtonsoft;

/// <summary>
/// Custom converter for (de)serializing <see cref="NameValueCollection" />.
/// </summary>
/// <remarks>
/// The reader is the strings-mode job data reader, and <see cref="StoredProperties" /> holds the rules it
/// shares with the built-in serializer's twin: a number or a boolean is read as its string, and a value
/// with no string form fails naming the setting.
/// </remarks>
internal sealed class NameValueCollectionConverter : JsonConverter
{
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
        // when the text carried none; the built-in serializer hands the text back, and so does this.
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
                    case JsonToken.Integer when reader.Value is long integer:
                        properties.AddConverted(key, integer);
                        break;
                    case JsonToken.Integer:
                        // Past a long, Json.NET reads a BigInteger; the built-in reader reads a double.
                        properties.AddConverted(key, (double) (BigInteger) reader.Value!);
                        break;
                    case JsonToken.Float:
                        properties.AddConverted(key, Convert.ToDouble(reader.Value, CultureInfo.InvariantCulture));
                        break;
                    case JsonToken.Boolean:
                        properties.AddConverted(key, (bool) reader.Value!);
                        break;
                    default:
                        throw StoredProperties.NoStringForm(key, isArray: reader.TokenType == JsonToken.StartArray);
                }
            }

            return properties;
        }
        finally
        {
            reader.DateParseHandling = previous;
        }
    }

    public override bool CanConvert(Type objectType)
    {
        return objectType == typeof(NameValueCollection);
    }
}
