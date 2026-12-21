using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace Quartz.Util;

internal static class Utf8JsonWriterExtensions
{
    public static void WriteString(this Utf8JsonWriter writer, string propertyName, DateTimeOffset? value)
    {
        if (value.HasValue)
        {
            writer.WriteString(propertyName, value.Value);
        }
        else
        {
            writer.WriteNull(propertyName);
        }
    }

    public static DateTimeOffset? GetDateTimeOffsetOrNull(this JsonElement jsonElement)
    {
        if (jsonElement.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return jsonElement.GetDateTimeOffset();
    }

    public static void WriteString(this Utf8JsonWriter writer, string propertyName, TimeSpan value)
    {
        writer.WriteString(propertyName, value.ToString("c"));
    }

    public static TimeSpan GetTimeSpan(this JsonElement jsonElement)
    {
        var value = jsonElement.GetString() ?? "";
        var result = TimeSpan.ParseExact(value, "c", CultureInfo.InvariantCulture);
        return result;
    }

    public static void WriteTimeZoneInfo(this Utf8JsonWriter writer, string propertyName, TimeZoneInfo value)
    {
        writer.WriteString(propertyName, value.Id);
    }

    public static TimeZoneInfo GetTimeZone(this JsonElement jsonElement)
    {
        var timeZoneId = jsonElement.GetString();
        return TimeZoneUtil.FindTimeZoneById(timeZoneId!);
    }

    public static void WriteEnum<T>(this Utf8JsonWriter writer, string propertyName, T value) where T : Enum
    {
        writer.WritePropertyName(propertyName);
        writer.WriteEnumValue(value);
    }

    public static void WriteEnumValue<T>(this Utf8JsonWriter writer, T value) where T : Enum
    {
        writer.WriteStringValue(value.ToString());
    }

    public static T GetEnum<T>(this JsonElement jsonElement) where T : Enum
    {
        var value = jsonElement.GetString() ?? "";
        var result = Enum.Parse(typeof(T), value, ignoreCase: true);
        return (T) result;
    }

    public static void WriteTimeOfDay(this Utf8JsonWriter writer, string propertyName, TimeOfDay value, JsonSerializerOptions options)
    {
        writer.WriteStartObject(propertyName);

        writer.WriteNumber(options.GetPropertyName("Hour"), value.Hour);
        writer.WriteNumber(options.GetPropertyName("Minute"), value.Minute);
        writer.WriteNumber(options.GetPropertyName("Second"), value.Second);

        writer.WriteEndObject();
    }

    public static TimeOfDay GetTimeOfDay(this JsonElement jsonElement, JsonSerializerOptions options)
    {
        var hour = jsonElement.GetProperty(options.GetPropertyName("Hour")).GetInt32();
        var minute = jsonElement.GetProperty(options.GetPropertyName("Minute")).GetInt32();
        var second = jsonElement.GetProperty(options.GetPropertyName("Second")).GetInt32();

        return new TimeOfDay(hour, minute, second);
    }

    public static void WriteDateTimeArray(this Utf8JsonWriter writer, string propertyName, IEnumerable<DateTime> values)
    {
        WriteArray(writer, propertyName, values, (w, v) => w.WriteStringValue(v));
    }

    public static DateTime[] GetDateTimeArray(this JsonElement jsonElement)
    {
        var result = jsonElement.GetArray(x => x.GetDateTime());
        return result;
    }

    public static void WriteBooleanArray(this Utf8JsonWriter writer, string propertyName, IEnumerable<bool> values)
    {
        WriteArray(writer, propertyName, values, (w, v) => w.WriteBooleanValue(v));
    }

    public static bool[] GetBooleanArray(this JsonElement jsonElement)
    {
        var result = jsonElement.GetArray(x => x.GetBoolean());
        return result;
    }

    public static void WriteArray<T>(this Utf8JsonWriter writer, string propertyName, IEnumerable<T> values, Action<Utf8JsonWriter, T> valueWriter)
    {
        writer.WritePropertyName(propertyName);
        writer.WriteStartArray();
        foreach (var value in values)
        {
            valueWriter(writer, value);
        }

        writer.WriteEndArray();
    }

    public static T[] GetArray<T>(this JsonElement jsonElement, Func<JsonElement, T> valueGetter)
    {
        var result = jsonElement
            .EnumerateArray()
            .Select(valueGetter)
            .ToArray();

        return result;
    }

    public static void WriteKey<T>(this Utf8JsonWriter writer, string propertyName, Key<T>? key, JsonSerializerOptions options)
    {
        if (key == null)
        {
            writer.WriteNull(propertyName);
            return;
        }

        writer.WriteStartObject(propertyName);
        writer.WriteString(options.GetPropertyName("Name"), key.Name);
        writer.WriteString(options.GetPropertyName("Group"), key.Group);
        writer.WriteEndObject();
    }

    public static TriggerKey GetTriggerKey(this JsonElement jsonElement, JsonSerializerOptions options)
    {
        var name = jsonElement.GetProperty(options.GetPropertyName("Name")).GetString();
        var group = jsonElement.GetProperty(options.GetPropertyName("Group")).GetString();

        return new TriggerKey(name!, group!);
    }

    public static JobKey? GetJobKey(this JsonElement jsonElement, JsonSerializerOptions options)
    {
        if (jsonElement.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        var name = jsonElement.GetProperty(options.GetPropertyName("Name")).GetString();
        var group = jsonElement.GetProperty(options.GetPropertyName("Group")).GetString();

        return new JobKey(name!, group!);
    }

    public static void WriteJobDataMapValue<T>(this Utf8JsonWriter writer, T jobDataMap, JsonSerializerOptions options) where T : IDictionary
    {
        // Refused before the first byte is written: a value GetJobDataMap below cannot hand back is a
        // blob in the database that every later read fails on (#3495).
        foreach (object? key in jobDataMap.Keys)
        {
            JobDataValues.Refuse(key.ToString()!, jobDataMap[key], options);
        }

        writer.WriteStartObject();

        foreach (object? key in jobDataMap.Keys)
        {
            writer.WritePropertyName(key.ToString()!);
            JsonSerializer.Serialize(writer, jobDataMap[key], options);
        }

        writer.WriteEndObject();
    }

    /// <summary>
    /// The property name Json.NET writes a value's type under, which is metadata rather than an entry
    /// of the map it sits in.
    /// </summary>
    internal const string TypeMarker = "$type";

    public static JobDataMap GetJobDataMap(this JsonElement jsonElement, JsonSerializerOptions options)
    {
        var result = new JobDataMap();

        foreach (JsonProperty property in jsonElement.EnumerateObject())
        {
            result.Add(property.Name, ReadJobDataValue(property.Value, options)!);
        }

        result.ClearDirtyFlag();
        return result;
    }

    /// <summary>
    /// One job data value as the typed reader hands it back: a string, a bool, an int, a long, a double,
    /// null or a <c>Dictionary&lt;string, string&gt;</c>.
    /// </summary>
    /// <remarks>
    /// The strings-mode reader asks this too, for a map the store wrote typed (#4582).
    /// </remarks>
    internal static object? ReadJobDataValue(JsonElement value, JsonSerializerOptions options)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.String:
                return value.GetString();
            case JsonValueKind.True:
                return true;
            case JsonValueKind.False:
                return false;
            case JsonValueKind.Null:
                return null;
            case JsonValueKind.Number:
                if (value.TryGetInt32(out int intValue))
                {
                    return intValue;
                }

                if (value.TryGetInt64(out long longValue))
                {
                    return longValue;
                }

                return value.GetDouble();
            case JsonValueKind.Object:
                Dictionary<string, string>? stringMap = value.Deserialize<Dictionary<string, string>>(options);

                // A blob Quartz.Serialization.Json wrote carries the type it wrote the map under,
                // because Json.NET names the type of any value an object-typed slot cannot. That is
                // metadata to the reader that wrote it, and it has to be metadata here too: handing
                // it back would put an assembly-qualified type name into the application's own key
                // space, under a name it never stored anything at (#3582).
                stringMap?.Remove(TypeMarker);
                return stringMap;
            default:
                throw new JsonException($"Unsupported value kind: {value.ValueKind}");
        }
    }

    internal static string GetPropertyName(this JsonSerializerOptions options, string propertyName)
    {
        return options.PropertyNamingPolicy?.ConvertName(propertyName) ?? propertyName;
    }

    public static JsonElement? GetPropertyOrNull(this JsonElement element, string propertyName)
    {
        return element.TryGetProperty(propertyName, out var result) ? result : null;
    }
}