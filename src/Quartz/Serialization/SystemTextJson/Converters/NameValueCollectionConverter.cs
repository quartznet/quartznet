using System.Collections.Specialized;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Quartz.Serialization.SystemTextJson.Converters;

/// <summary>
/// Custom converter for (de)serializing <see cref="NameValueCollection" />.
/// </summary>
/// <remarks>
/// The reader is the strings-mode job data reader, and <see cref="StoredProperties" /> holds the rules it
/// shares with <c>Quartz.Serialization.Newtonsoft</c>'s twin: a number or a boolean is read as its string,
/// and a value with no string form fails naming the setting.
/// </remarks>
internal sealed class NameValueCollectionConverter : JsonConverter<NameValueCollection>
{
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
            throw StoredProperties.NotAnObject(reader.TokenType.ToString());
        }

        StoredProperties properties = new();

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
                case JsonTokenType.Number when reader.TryGetInt64(out long integer):
                    properties.AddConverted(key, integer);
                    break;
                case JsonTokenType.Number:
                    properties.AddConverted(key, reader.GetDouble());
                    break;
                case JsonTokenType.True:
                case JsonTokenType.False:
                    properties.AddConverted(key, reader.TokenType == JsonTokenType.True);
                    break;
                default:
                    throw StoredProperties.NoStringForm(key, isArray: reader.TokenType == JsonTokenType.StartArray);
            }
        }

        return properties;
    }
}
