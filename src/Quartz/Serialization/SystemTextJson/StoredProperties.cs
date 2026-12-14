#region License

/*
 * All content copyright Marko Lahma, unless otherwise indicated. All rights reserved.
 *
 * Licensed under the Apache License, Version 2.0 (the "License"); you may not
 * use this file except in compliance with the License. You may obtain a copy
 * of the License at
 *
 *   http://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS, WITHOUT
 * WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied. See the
 * License for the specific language governing permissions and limitations
 * under the License.
 *
 */

#endregion

using System.Collections.Specialized;
using System.Globalization;

namespace Quartz.Serialization.SystemTextJson;

/// <summary>
/// A job data map as the strings-mode reader reads it (<c>StoreJobDataAsStrings</c>, the flat key
/// <c>quartz.jobStore.useProperties</c>), and the rules both serializers' readers share.
/// </summary>
/// <remarks>
/// <para>
/// A store with the setting on writes nothing but strings (<c>StdAdoDelegate.ConvertToProperty</c>
/// refuses anything else), so a number or a boolean in a map it reads was written by a process with
/// the setting off (#4582). Such a token is read as the text <see cref="JobDataMap.PutAsString{T}" />
/// stores for the value the setting-off reader would have handed back: an integer that fits a
/// <see cref="long" /> as its digits, any other number as the <see cref="double" />'s shortest
/// round-trip text, a boolean as <c>True</c> or <c>False</c>, all culture-invariant. So the typed
/// readers answer the same whichever process wrote the map, and both serializers read one map alike.
/// A decimal's trailing zeros and the digits past a double's precision are not kept, as the
/// setting-off reader does not keep them either.
/// </para>
/// <para>
/// <see cref="FirstConvertedKey" /> is how the store learns that it read such a map, and says so once.
/// The converters live in two assemblies, so the mark is a type of this one that both of them build.
/// </para>
/// </remarks>
internal sealed class StoredProperties : NameValueCollection
{
    /// <summary>
    /// The key of the first entry read from a token that was not a string, or <see langword="null" />
    /// when every entry was a string or a null.
    /// </summary>
    public string? FirstConvertedKey { get; private set; }

    /// <summary>Adds an entry read from a number token that fits a <see cref="long" />.</summary>
    public void AddConverted(string key, long value) => AddConverted(key, value.ToString(CultureInfo.InvariantCulture));

    /// <summary>Adds an entry read from any other number token.</summary>
    public void AddConverted(string key, double value) => AddConverted(key, value.ToString(CultureInfo.InvariantCulture));

    /// <summary>Adds an entry read from a boolean token, as <see cref="JobDataMap.PutAsString(string, bool)" /> writes it.</summary>
    public void AddConverted(string key, bool value) => AddConverted(key, value.ToString());

    private void AddConverted(string key, string value)
    {
        FirstConvertedKey ??= key;
        Add(key, value);
    }

    /// <summary>
    /// The failure for an entry with no string form: an object or an array, which only a process with
    /// the setting off writes.
    /// </summary>
    /// <param name="key">The entry's key.</param>
    /// <param name="isArray">Whether the value is an array rather than an object.</param>
    public static JsonSerializationException NoStringForm(string key, bool isArray)
    {
        string kind = isArray ? "an array" : "an object";
        return new JsonSerializationException(
            $"Job data entry '{key}' holds {kind}, which has no string form, and this job data map is read as strings, " +
            "as a store with StoreJobDataAsStrings on (the flat key quartz.jobStore.useProperties) reads it. " +
            "The map was written by a process with the setting off: every process over one store has to agree on the setting. " +
            "Turn it off here, or store the entry as a string.");
    }

    /// <summary>
    /// The failure for a payload that is not a JSON object, which no job data map is.
    /// </summary>
    /// <param name="token">The token found where the map should start.</param>
    public static JsonSerializationException NotAnObject(string token)
    {
        return new JsonSerializationException(
            $"A job data map stored as strings is a JSON object, and this payload holds {token} where the map should be.");
    }
}
