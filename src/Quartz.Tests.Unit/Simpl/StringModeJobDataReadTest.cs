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
using System.Linq;
using System.Text;

using Quartz.Impl.AdoJobStore;
using Quartz.Simpl;
using Quartz.Spi;

namespace Quartz.Tests.Unit.Simpl;

/// <summary>
/// What the strings-mode reader (<c>UseProperties</c>, the flat key <c>quartz.jobStore.useProperties</c>)
/// makes of each JSON token, for both serializers.
/// </summary>
/// <remarks>
/// A store reads a job data map with this reader whenever the setting is on, and only a process with
/// the setting off writes a token that is not a string. So every case past a string and a null is a
/// map from a process that disagrees on the setting (#4582): it is read as a string, never dropped, and
/// a value with no string form fails naming the setting.
/// </remarks>
[TestFixture(typeof(SystemTextJsonObjectSerializer), typeof(JsonSerializationException))]
[TestFixture(typeof(JsonObjectSerializer), typeof(Newtonsoft.Json.JsonSerializationException))]
public sealed class StringModeJobDataReadTest
{
    private readonly Type serializerType;
    private readonly Type failureType;
    private IObjectSerializer serializer;

    /// <param name="serializerType">The serializer under test.</param>
    /// <param name="failureType">The exception the serializer's own converters throw, and wraps with the payload.</param>
    public StringModeJobDataReadTest(Type serializerType, Type failureType)
    {
        this.serializerType = serializerType;
        this.failureType = failureType;
    }

    [SetUp]
    public void SetUp()
    {
        serializer = Create(serializerType);
    }

    private static IEnumerable<TestCaseData> Tokens()
    {
        yield return Case("int", "123", "123");
        yield return Case("negative", "-7", "-7");
        yield return Case("long", "9000000000", "9000000000");
        yield return Case("double", "12.34", "12.34");
        yield return Case("exponent", "1E+20", "1E+20");
        yield return Case("whole double", "1.0", "1");
        yield return Case("decimal", "1.50", "1.5");
        yield return Case("beyond long", "12345678901234567890", "1.2345678901234567E+19");

        // Rounded to nearest by both serializers: a cast from Json.NET's BigInteger truncated to ...955E+19.
        yield return Case("ulong max", "18446744073709551615", "1.8446744073709552E+19");
        yield return Case("true", "true", "True");
        yield return Case("false", "false", "False");
        yield return Case("string", "\"home\"", "home");
        yield return Case("null", "null", null);
    }

    private static TestCaseData Case(string name, string token, string expected)
    {
        return new TestCaseData(token, expected).SetName("{m}(" + name + ")");
    }

    [TestCaseSource(nameof(Tokens))]
    public void AScalarTokenIsReadAsItsString(string token, string expected)
    {
        NameValueCollection properties = Read($$"""{"before":"a","entry":{{token}},"after":"b"}""");

        properties.AllKeys.Should().Equal(new[] { "before", "entry", "after" },
            "an entry that is not a string is read as one, not dropped, and the entries around it are kept");
        properties["entry"].Should().Be(expected);
        properties["before"].Should().Be("a");
        properties["after"].Should().Be("b");
    }

    /// <summary>
    /// A number or a boolean is read as the text <c>PutAsString</c> stores for that value, the one a
    /// process with the setting on would have written, so the typed readers answer the same.
    /// </summary>
    [Test]
    public void ATokenReadsAsTheTextPutAsStringStoresForItsValue()
    {
        JobDataMap typed = new JobDataMap
        {
            { "int", 123 },
            { "long", 9_000_000_000L },
            { "double", 12.34 },
            { "decimal", 1.5m },
            { "float", 1.5f },
            { "bool", true },
        };

        JobDataMap asStrings = new JobDataMap();
        asStrings.PutAsString("int", 123);
        asStrings.PutAsString("long", 9_000_000_000L);
        asStrings.PutAsString("double", 12.34);

        // 3.x has no PutAsString(string, decimal); this is the invariant text such an overload stores.
        asStrings["decimal"] = 1.5m.ToString(CultureInfo.InvariantCulture);
        asStrings.PutAsString("float", 1.5f);
        asStrings.PutAsString("bool", true);

        foreach (IObjectSerializer writer in new[] { Create(typeof(SystemTextJsonObjectSerializer)), Create(typeof(JsonObjectSerializer)) })
        {
            NameValueCollection read = serializer.DeSerialize<NameValueCollection>(writer.Serialize(typed));

            foreach (string key in asStrings.Keys)
            {
                read[key].Should().Be((string) asStrings[key], "{0} written by {1}", key, writer.GetType().Name);
            }

            JobDataMap map = AsMap(read);
            map.GetInt("int").Should().Be(123);
            map.GetLong("long").Should().Be(9_000_000_000L);
            map.GetDouble("double").Should().Be(12.34);
            Convert.ToDecimal(map["decimal"], CultureInfo.InvariantCulture).Should().Be(1.5m);
            map.GetFloat("float").Should().Be(1.5f);
            map.GetBoolean("bool").Should().BeTrue();
        }
    }

    /// <summary>
    /// Where the typed readers do not answer the same from both sides: the accessors convert with
    /// <see cref="Convert" />, which rounds and counts a number and a boolean, and refuses a string that does
    /// not parse as the type asked for.
    /// </summary>
    [Test]
    public void TheAccessorsDivergeOnlyWhereTheyConvert()
    {
        byte[] json = Encoding.UTF8.GetBytes("""{"fraction":2.5,"flag":true,"one":1}""");
        JobDataMap typed = serializer.DeSerialize<JobDataMap>(json);
        JobDataMap strings = AsMap(serializer.DeSerialize<NameValueCollection>(json));

        typed.GetInt("fraction").Should().Be(2);
        typed.GetLong("flag").Should().Be(1);
        typed.GetBoolean("one").Should().BeTrue();

        strings.Invoking(x => x.GetInt("fraction")).Should().Throw<InvalidCastException>();
        strings.Invoking(x => x.GetLong("flag")).Should().Throw<InvalidCastException>();
        strings.Invoking(x => x.GetBoolean("one")).Should().Throw<InvalidCastException>(
            "Convert.ToBoolean takes \"True\" and \"False\", not \"1\"");
    }

    [Test]
    public void TheTextIsTheSameWhateverTheCulture()
    {
        CultureInfo previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fi-FI");
        try
        {
            NameValueCollection read = Read("""{"double":12.34,"exponent":1E+20}""");

            read["double"].Should().Be("12.34", "a decimal comma would be text no invariant reader parses back");
            read["exponent"].Should().Be("1E+20", "and so would a culture's exponent");
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [TestCase("""{"nested":{"one":"1"}}""", "an object", TestName = "{m}(object)")]
    [TestCase("""{"nested":["one",{"two":"2"}]}""", "an array that holds an object or an array", TestName = "{m}(array holding an object)")]
    [TestCase("""{"nested":[1,["two"]]}""", "an array that holds an object or an array", TestName = "{m}(array holding an array)")]
    public void AValueWithNoStringFormFailsNamingTheSettingAndTheEntry(string json, string kind)
    {
        Action read = () => Read(json);

        Exception failure = read.Should().Throw<Exception>().Which;
        failure.Should().BeOfType(failureType, "the serializer wraps its converters' failures");
        failure.Message.Should().NotContain("nested", "a store passes this message on, and job data can hold secrets");
        failure.InnerException.Should().BeOfType(failureType, "and quotes the payload one level further in");
        failure.InnerException.InnerException.Should().BeOfType(failureType);
        string message = failure.InnerException.InnerException.Message;

        message.Should()
            .Contain("'nested'", "the entry the application has to change")
            .And.Contain(kind)
            .And.Contain("UseProperties", "the setting, under the name of its typed option")
            .And.Contain("quartz.jobStore.useProperties", "and under its flat key")
            .And.Contain("with the setting off", "and how the map came to hold it");
    }

    /// <summary>
    /// An array of scalars loaded before as its strings joined with a comma, which is how a
    /// <see cref="NameValueCollection" /> joins the values of one key; its numbers and booleans were dropped.
    /// It keeps loading, each element read by the rule a scalar entry is.
    /// </summary>
    [TestCase("""["p","q"]""", "p,q", false, TestName = "{m}(strings)")]
    [TestCase("""["p",null,"q"]""", "p,q", false, TestName = "{m}(strings and a null)")]
    [TestCase("""[1,2.5,true]""", "1,2.5,True", true, TestName = "{m}(numbers and a boolean)")]
    [TestCase("""["p",7]""", "p,7", true, TestName = "{m}(mixed)")]
    [TestCase("""[]""", "", false, TestName = "{m}(empty)")]
    public void AnArrayOfScalarsIsReadAsItsElementsJoined(string array, string expected, bool converted)
    {
        NameValueCollection properties = Read($$"""{"before":"a","tags":{{array}}}""");

        properties.AllKeys.Should().Equal(new[] { "before", "tags" });
        properties["tags"].Should().Be(expected);
        properties.Should().BeOfType<StoredProperties>().Which.FirstConvertedKey.Should().Be(converted ? "tags" : null,
            "a converted element is a mismatch the store reports, a string is what was read before too");
    }

    /// <summary>
    /// A map that names a scan listener is written typed even with the setting on, so it is read typed:
    /// what the setting-off reader of the same serializer reads, with nothing converted or refused.
    /// </summary>
    /// <remarks>
    /// That includes a timestamp-looking string, which System.Text.Json's setting-off reader hands back as the
    /// text and Json.NET's, which parses dates, as a <see cref="DateTimeOffset" />. The scan jobs read either
    /// with <c>GetDateTime</c>.
    /// </remarks>
    [TestCase("FILE_SCAN_LISTENER_NAME")]
    [TestCase("DIRECTORY_SCAN_LISTENER_NAME")]
    public void AMapThatNamesAScanListenerIsReadTyped(string listenerKey)
    {
        byte[] json = Encoding.UTF8.GetBytes(
            $$"""{"{{listenerKey}}":"inbox","MINIMUM_UPDATE_AGE":5000,"INCLUDE_SUB_DIRECTORIES":false,"ratio":0.5,"LAST_MODIFIED_TIME":"2031-06-17T10:00:00+00:00","CURRENT_FILE_LIST":{"a.txt":"638000000000000000"},"note":null}""");

        StoredProperties properties = serializer.DeSerialize<NameValueCollection>(json).Should().BeOfType<StoredProperties>().Subject;

        properties.FirstConvertedKey.Should().BeNull("nothing was converted: the map is read as it was written");
        properties.TypedMap.Should().NotBeNull();
        Dictionary<string, object> typed = properties.TypedMap;
        JobDataMap expected = serializer.DeSerialize<JobDataMap>(json);
        typed.Keys.Should().BeEquivalentTo(expected.Keys);
        foreach (KeyValuePair<string, object> entry in expected)
        {
            // The typed answer is the setting-off reader's, value for value and type for type.
            typed[entry.Key]?.GetType().Should().Be(entry.Value?.GetType(), entry.Key);
            typed[entry.Key].Should().BeEquivalentTo(entry.Value, entry.Key);
        }

        new JobDataMap((IDictionary<string, object>) typed).GetDateTime("LAST_MODIFIED_TIME").Should().Be(expected.GetDateTime("LAST_MODIFIED_TIME"));
        typed["CURRENT_FILE_LIST"].Should().BeOfType<Dictionary<string, string>>();
    }

    [Test]
    public void AMapOfStringsIsNeverReadTyped()
    {
        StoredProperties properties = Read("""{"FILE_SCAN_LISTENER_NAME":"inbox","where":"home"}""").Should().BeOfType<StoredProperties>().Subject;

        properties.TypedMap.Should().BeNull("a map of strings reads the same either way, and costs nothing more to read");
    }

    /// <summary>
    /// The old reader started its collection over at a nested object, so the entries before it were lost
    /// and the object's members became entries of their own.
    /// </summary>
    [Test]
    public void ANestedObjectIsNeverReadAsTheMapItself()
    {
        Action read = () => Read("""{"before":"a","nested":{"inner":"x"}}""");

        read.Should().Throw<Exception>(
                "an inner object's members are not the map's entries, and reading them as such hands a job data it was never given")
            .Which.Should().BeOfType(failureType);
    }

    [Test]
    public void APayloadThatIsNotAnObjectIsRefused()
    {
        Action read = () => Read("""["one"]""");

        Exception failure = read.Should().Throw<Exception>().Which;
        failure.Should().BeOfType(failureType);
        failure.InnerException.InnerException.Message.Should().Contain("StartArray");
    }

    [Test]
    public void ANullPayloadIsNoMap()
    {
        Read("null").Should().BeNull("null is what both serializers make of a JSON null where a reference was expected");
    }

    [Test]
    public void AMapOfStringsRoundTrips()
    {
        NameValueCollection original = new NameValueCollection { { "where", "home" }, { "count", "5" } };

        NameValueCollection read = serializer.DeSerialize<NameValueCollection>(serializer.Serialize(original));

        read.AllKeys.Should().Equal(new[] { "where", "count" });
        read["where"].Should().Be("home");
        read["count"].Should().Be("5");
    }

    /// <summary>
    /// A collection this reader hands back is written back as the object it holds. The reader hands back
    /// its own subclass, and the serializer picks the writer by the value's runtime type, so a converter
    /// that answered for <see cref="NameValueCollection" /> alone let the collection be written as the
    /// array of its keys, which no reader takes back.
    /// </summary>
    [TestCase("""{"where":"home","count":"5"}""", TestName = "{m}(strings)")]
    [TestCase("""{"where":"home","count":5,"flag":true}""", TestName = "{m}(converted)")]
    [TestCase("""{"FILE_SCAN_LISTENER_NAME":"inbox","MINIMUM_UPDATE_AGE":5000,"CURRENT_FILE_LIST":{"a.txt":"1"}}""", TestName = "{m}(scan map)")]
    public void ACollectionReadAsStringsIsWrittenBackAsTheObjectItHolds(string json)
    {
        NameValueCollection read = Read(json);

        byte[] written = serializer.Serialize(read);

        Encoding.UTF8.GetString(written).TrimStart().Should().StartWith("{",
            "a collection of names and values is written as a JSON object, not as the array of its keys");
        NameValueCollection again = serializer.DeSerialize<NameValueCollection>(written);
        again.AllKeys.Should().Equal(read.AllKeys);
        foreach (string key in read.AllKeys)
        {
            again[key].Should().Be(read[key], key);
        }
    }

    /// <summary>
    /// A converted entry is written back as the string it was read as, which is what a process with the
    /// setting on writes for it, so the map read again is a map of strings and nothing more is converted.
    /// </summary>
    [Test]
    public void AConvertedEntryIsWrittenBackAsItsString()
    {
        NameValueCollection read = Read("""{"where":"home","count":5,"flag":true}""");

        StoredProperties again = serializer.DeSerialize<NameValueCollection>(serializer.Serialize(read)).Should().BeOfType<StoredProperties>().Subject;

        again["count"].Should().Be("5");
        again["flag"].Should().Be("True");
        again.FirstConvertedKey.Should().BeNull("written back, every entry is a string");
    }

    /// <summary>
    /// A scan map's collection holds its strings view, and that is what it writes back: a number as its
    /// string, and the object it has no string for as <see langword="null" />. Its typed answer is not
    /// carried by the collection, so the map read again is a map of strings and no longer answers typed.
    /// The store never writes back a collection it read: it hands the typed answer to the job, and
    /// <c>SerializeJobData</c> writes a map naming a scan listener typed.
    /// </summary>
    [Test]
    public void AScanMapsCollectionIsWrittenBackAsItsStringsView()
    {
        StoredProperties read = Read("""{"FILE_SCAN_LISTENER_NAME":"inbox","MINIMUM_UPDATE_AGE":5000,"CURRENT_FILE_LIST":{"a.txt":"1"}}""")
            .Should().BeOfType<StoredProperties>().Subject;
        read.TypedMap.Should().NotBeNull("the premise: a map naming a scan listener is answered typed");

        StoredProperties again = serializer.DeSerialize<NameValueCollection>(serializer.Serialize(read)).Should().BeOfType<StoredProperties>().Subject;

        again["FILE_SCAN_LISTENER_NAME"].Should().Be("inbox");
        again["MINIMUM_UPDATE_AGE"].Should().Be("5000");
        again.AllKeys.Should().Contain("CURRENT_FILE_LIST");
        again["CURRENT_FILE_LIST"].Should().BeNull("a collection of strings has no form for the file list");
        again.TypedMap.Should().BeNull("a map of strings is not answered typed");
    }

    private NameValueCollection Read(string json) => serializer.DeSerialize<NameValueCollection>(Encoding.UTF8.GetBytes(json));

    private static JobDataMap AsMap(NameValueCollection read)
    {
        return new JobDataMap((IDictionary<string, object>) read.AllKeys.ToDictionary(x => x, x => (object) read[x]));
    }

    private static IObjectSerializer Create(Type serializerType)
    {
        IObjectSerializer created = (IObjectSerializer) Activator.CreateInstance(serializerType);
        created.Initialize();
        return created;
    }
}
