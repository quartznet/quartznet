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
/// A store with the setting on writes a map as strings (<c>StdAdoDelegate.ConvertToProperty</c> refuses
/// anything else), with one exception: a map that names a scan listener, <see cref="FileScanListenerName" />
/// or <see cref="DirectoryScanListenerName" />, is written typed whatever the setting
/// (<c>StdAdoDelegate.SerializeJobData</c>), and holds a long, a bool and, once <c>DirectoryScanJob</c> has
/// run, a <c>Dictionary&lt;string, string&gt;</c>. The read mirrors the write: such a map is answered as
/// <see cref="TypedMap" />, with nothing converted and nothing refused. Its numbers, booleans and objects are
/// what the setting-off reader of the same serializer reads. Its strings are the text stored: with
/// System.Text.Json that is the setting-off reader's answer too, but Json.NET's makes a timestamp-looking
/// string a <see cref="DateTimeOffset" />, and this reader keeps it a string. The scan jobs read either. Its typed values are kept only for the entries that are not strings, so a map of strings,
/// the common case, costs nothing more.
/// </para>
/// <para>
/// Any other number or boolean was written by a process with the setting off (#4582). It is read as the
/// text <see cref="JobDataMap.PutAsString{T}" /> stores for the value the setting-off reader would have
/// handed back: an integer that fits a <see cref="long" /> as its digits, any other number as the
/// <see cref="double" />'s shortest round-trip text, a boolean as <c>True</c> or <c>False</c>, all
/// culture-invariant. So both serializers read one map alike. An array of scalars is read as its
/// elements, each by the same rule, joined with a comma, as <see cref="NameValueCollection" /> joins the
/// values of one key. An object, or an array that holds one or another array, has no string form and is
/// refused, naming the setting. <see cref="FirstConvertedKey" /> is how the store learns that it read
/// such a map, and says so once.
/// </para>
/// <para>
/// The converters live in two assemblies, so this is a type of this one that both of them build.
/// </para>
/// </remarks>
internal sealed class StoredProperties : NameValueCollection
{
    /// <summary>The key <c>FileScanJob</c> names its listener under.</summary>
    internal const string FileScanListenerName = "FILE_SCAN_LISTENER_NAME";

    /// <summary>The key <c>DirectoryScanJob</c> names its listener under.</summary>
    internal const string DirectoryScanListenerName = "DIRECTORY_SCAN_LISTENER_NAME";

    private Dictionary<string, Func<object?>>? typedValues;
    private JsonSerializationException? refusal;

    /// <summary>
    /// The key of the first entry read from a number or a boolean, or <see langword="null" /> when every
    /// entry was a string or a null, or the map was read typed.
    /// </summary>
    public string? FirstConvertedKey { get; private set; }

    /// <summary>
    /// The map read typed, when it names a scan listener and so was written typed; otherwise
    /// <see langword="null" />. A timestamp-looking string stays a string, with either serializer.
    /// </summary>
    public Dictionary<string, object?>? TypedMap { get; private set; }

    /// <summary>The text of an integer that fits a <see cref="long" />.</summary>
    public static string Format(long value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>The text of any other number.</summary>
    public static string Format(double value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>The text of a boolean, as <see cref="JobDataMap.PutAsString(string, bool)" /> writes it.</summary>
    public static string Format(bool value) => value.ToString();

    /// <summary>Adds an entry read from a number or a boolean.</summary>
    /// <param name="key">The entry's key.</param>
    /// <param name="text">The value's text, from <see cref="Format(long)" /> and its overloads.</param>
    /// <param name="typedValue">What the setting-off reader of this serializer reads the token as.</param>
    public void AddConverted(string key, string text, object typedValue)
    {
        AddConvertedElement(key, text);
        (typedValues ??= new Dictionary<string, Func<object?>>(StringComparer.Ordinal))[key] = () => typedValue;
    }

    /// <summary>Adds an element of an array, read from a number or a boolean.</summary>
    public void AddConvertedElement(string key, string text)
    {
        FirstConvertedKey ??= key;
        Add(key, text);
    }

    /// <summary>
    /// Records an entry with no string form, refused when the map turns out not to name a scan listener.
    /// </summary>
    /// <param name="key">The entry's key.</param>
    /// <param name="kind">What it holds, for the message: "an object", or an array that holds structure.</param>
    /// <param name="typedValue">
    /// What the setting-off reader reads it as, asked only of a map that names a scan listener; an array,
    /// which no writer puts in such a map, passes <see langword="null" /> and keeps what was read of it.
    /// </param>
    public void AddStructure(string key, string kind, Func<object?>? typedValue)
    {
        refusal ??= NoStringForm(key, kind);

        // Keeps the key among AllKeys for the typed answer; a null among a key's values joins as nothing.
        Add(key, value: null);
        if (typedValue is not null)
        {
            (typedValues ??= new Dictionary<string, Func<object?>>(StringComparer.Ordinal))[key] = typedValue;
        }
    }

    /// <summary>
    /// Ends the read: answers a map that names a scan listener typed, and throws for an entry with no
    /// string form in any other map.
    /// </summary>
    /// <exception cref="JsonSerializationException">The map holds an entry with no string form.</exception>
    public StoredProperties Complete()
    {
        if (typedValues is null && refusal is null)
        {
            return this;
        }

        string?[] keys = AllKeys;
        if (Array.Exists(keys, x => x is FileScanListenerName or DirectoryScanListenerName))
        {
            Dictionary<string, object?> typed = new(keys.Length);
            foreach (string? key in keys)
            {
                typed[key!] = typedValues is not null && typedValues.TryGetValue(key!, out Func<object?>? read) ? read() : Get(key);
            }

            TypedMap = typed;
            FirstConvertedKey = null;
            return this;
        }

        if (refusal is not null)
        {
            throw refusal;
        }

        return this;
    }

    /// <summary>
    /// The failure for an entry with no string form, which only a process with the setting off writes.
    /// </summary>
    private static JsonSerializationException NoStringForm(string key, string kind)
    {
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
