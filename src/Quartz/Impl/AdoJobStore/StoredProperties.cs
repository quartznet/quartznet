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

using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Globalization;

namespace Quartz.Impl.AdoJobStore;

/// <summary>
/// A job data map as the strings-mode reader reads it (<c>UseProperties</c>, the flat key
/// <c>quartz.jobStore.useProperties</c>), and the rules both serializers' readers share.
/// </summary>
/// <remarks>
/// <para>
/// A store with the setting on writes a map as strings (<see cref="StdAdoDelegate.ConvertToProperty" />
/// refuses anything else), with one exception: a map that names a scan listener,
/// <see cref="FileScanListenerName" /> or <see cref="DirectoryScanListenerName" />, is written typed whatever
/// the setting (<see cref="StdAdoDelegate.SerializeJobData" />), and holds a long, a bool and, once
/// <c>DirectoryScanJob</c> has run, a <c>Dictionary&lt;string, string&gt;</c>. The read mirrors the write:
/// such a map is answered as <see cref="TypedMap" />, with nothing converted and nothing refused, each value
/// what the setting-off reader of the same serializer reads. Its typed values are kept only for the entries
/// that are not plain strings, so a map of strings, the common case, costs nothing more.
/// </para>
/// <para>
/// Any other number or boolean was written by a process with the setting off (#4582). It is read as the
/// text <see cref="JobDataMap.PutAsString(string, double)" /> and its overloads store for the value the
/// setting-off reader would have handed back: an integer that fits a <see cref="long" /> as its digits, any
/// other number as the <see cref="double" />'s shortest round-trip text, a boolean as <c>True</c> or
/// <c>False</c>, all culture-invariant. So both serializers read one map alike. An array of scalars is read
/// as its elements, each by the same rule, joined with a comma, as <see cref="NameValueCollection" /> joins
/// the values of one key. An object, or an array that holds one or another array, has no string form and is
/// refused, naming the setting. <see cref="FirstConvertedKey" /> is how the store learns that it read such a
/// map, and says so once.
/// </para>
/// <para>
/// The readers are in two packages, <c>Quartz.Serialization.Json</c> and
/// <c>Quartz.Serialization.SystemTextJson</c>, and the store that asks for <see cref="TypedMap" /> and
/// <see cref="FirstConvertedKey" /> is in this one, so this is an internal type of this assembly that both
/// packages build. Each package depends on the Quartz of its own version or later, so it is never run with a
/// Quartz that lacks this type. A host can update Quartz alone, though, so what the packages call here is a
/// contract with every later 3.x Quartz, to be kept as it is. Quartz with an older serializer package is
/// handed a plain <see cref="NameValueCollection" />, and reads as it did before.
/// </para>
/// </remarks>
internal sealed class StoredProperties : NameValueCollection
{
    /// <summary>The key <c>FileScanJob</c> names its listener under.</summary>
    internal const string FileScanListenerName = "FILE_SCAN_LISTENER_NAME";

    /// <summary>The key <c>DirectoryScanJob</c> names its listener under.</summary>
    internal const string DirectoryScanListenerName = "DIRECTORY_SCAN_LISTENER_NAME";

    private readonly Func<string, Exception> failure;
    private Dictionary<string, Func<object?>>? typedValues;
    private string? refusal;

    /// <param name="failure">
    /// The exception of the reader's own serializer, which its object serializer wraps with the payload as
    /// it wraps every failure of its converters.
    /// </param>
    public StoredProperties(Func<string, Exception> failure)
    {
        this.failure = failure;
    }

    /// <summary>
    /// The key of the first entry read from a number or a boolean, or <see langword="null" /> when every
    /// entry was a string or a null, or the map was read typed.
    /// </summary>
    public string? FirstConvertedKey { get; private set; }

    /// <summary>
    /// The map read typed, when it names a scan listener and so was written typed; otherwise
    /// <see langword="null" />.
    /// </summary>
    public Dictionary<string, object?>? TypedMap { get; private set; }

    /// <summary>The text of an integer that fits a <see cref="long" />.</summary>
    public static string Format(long value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// The text of any other number: the shortest that parses back to the same <see cref="double" />,
    /// culture-invariant, as <c>12.34</c> and <c>1E+20</c>.
    /// </summary>
    /// <remarks>
    /// "R" is that text on .NET Core 3.0 and later, where it is also what <c>ToString()</c> gives. On .NET
    /// Framework, "R" is 15 significant digits, or 17 when 15 do not parse back, which is the same text for a
    /// value whose shortest form has no more than 15 digits or needs all 17. Its check misjudges a few values,
    /// so text that does not parse back to the value is replaced by "G17", which always does.
    /// </remarks>
    public static string Format(double value)
    {
        string text = value.ToString("R", CultureInfo.InvariantCulture);
#if NETFRAMEWORK || NETSTANDARD2_0
        // Exact comparison on purpose: the question is whether the text is the same double.
        if (!double.IsNaN(value) && double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture) != value)
        {
            text = value.ToString("G17", CultureInfo.InvariantCulture);
        }
#endif
        return text;
    }

    /// <summary>The text of a boolean, as <see cref="JobDataMap.PutAsString(string, bool)" /> writes it.</summary>
    public static string Format(bool value) => value.ToString();

    /// <summary>
    /// The failure for a payload that is not a JSON object, which no job data map is.
    /// </summary>
    /// <param name="token">The token found where the map should start.</param>
    public static string NotAnObject(string token)
    {
        return $"A job data map stored as strings is a JSON object, and this payload holds {token} where the map should be.";
    }

    /// <summary>
    /// Adds a string entry whose typed value the setting-off reader answers differently from its text:
    /// with Json.NET, a timestamp-looking string, which its date parsing reads as a timestamp and this reader
    /// renders as it always has. Not a conversion, so nothing is reported.
    /// </summary>
    /// <param name="key">The entry's key.</param>
    /// <param name="text">The text read as strings.</param>
    /// <param name="typedValue">What the setting-off reader of this serializer reads the token as.</param>
    public void AddText(string key, string? text, object? typedValue)
    {
        Add(key, text);
        Keep(key, () => typedValue);
    }

    /// <summary>Adds an entry read from a number or a boolean.</summary>
    /// <param name="key">The entry's key.</param>
    /// <param name="text">The value's text, from <see cref="Format(long)" /> and its overloads.</param>
    /// <param name="typedValue">What the setting-off reader of this serializer reads the token as.</param>
    public void AddConverted(string key, string text, object typedValue)
    {
        AddConvertedElement(key, text);
        Keep(key, () => typedValue);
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
            Keep(key, typedValue);
        }
    }

    /// <summary>
    /// Ends the read: answers a map that names a scan listener typed, and throws for an entry with no
    /// string form in any other map.
    /// </summary>
    /// <exception cref="Exception">The map holds an entry with no string form: the reader's own failure.</exception>
    public StoredProperties Complete()
    {
        if (typedValues is null && refusal is null)
        {
            return this;
        }

        string?[] keys = AllKeys;
        if (Array.Exists(keys, x => x is FileScanListenerName or DirectoryScanListenerName))
        {
            Dictionary<string, object?> typed = new Dictionary<string, object?>(keys.Length);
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
            throw failure(refusal);
        }

        return this;
    }

    private void Keep(string key, Func<object?> typedValue)
    {
        (typedValues ??= new Dictionary<string, Func<object?>>(StringComparer.Ordinal))[key] = typedValue;
    }

    /// <summary>
    /// The failure for an entry with no string form, which only a process with the setting off writes.
    /// </summary>
    private static string NoStringForm(string key, string kind)
    {
        return $"Job data entry '{key}' holds {kind}, which has no string form, and this job data map is read as strings, " +
               "as a store with UseProperties on (the flat key quartz.jobStore.useProperties) reads it. " +
               "The map was written by a process with the setting off: every process over one store has to agree on the setting. " +
               "Turn it off here, or store the entry as a string.";
    }
}
