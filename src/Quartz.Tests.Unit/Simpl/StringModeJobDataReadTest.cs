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

#nullable enable

using System.Collections.Specialized;
using System.Globalization;
using System.Text;

using Quartz.Extensibility;
using Quartz.Impl;

namespace Quartz.Tests.Unit.Simpl;

/// <summary>
/// What the strings-mode reader (<c>StoreJobDataAsStrings</c>, the flat key
/// <c>quartz.jobStore.useProperties</c>) makes of each JSON token, for both serializers.
/// </summary>
/// <remarks>
/// A store reads a job data map with this reader whenever the setting is on, and only a process with
/// the setting off writes a token that is not a string. So every case past a string and a null is a
/// map from a process that disagrees on the setting (#4582): it is read as a string, never dropped, and
/// a value with no string form fails naming the setting.
/// </remarks>
[TestFixture(typeof(SystemTextJsonObjectSerializer))]
[TestFixture(typeof(NewtonsoftJsonObjectSerializer))]
public sealed class StringModeJobDataReadTest
{
    private readonly IObjectSerializer serializer;

    public StringModeJobDataReadTest(Type serializerType)
    {
        serializer = (IObjectSerializer) Activator.CreateInstance(serializerType)!;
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
        yield return Case("true", "true", "True");
        yield return Case("false", "false", "False");
        yield return Case("string", "\"home\"", "home");
        yield return Case("null", "null", null);

        // A string that looks like a timestamp is a string. Json.NET parses one into a DateTimeOffset
        // wherever it reads a value, and the reader used to hand it back reformatted, with the reading
        // machine's offset when the text carried none. System.Text.Json never did.
        yield return Case("timestamp", "\"1982-06-28T01:01:01\"", "1982-06-28T01:01:01");
        yield return Case("timestamp with offset", "\"1982-06-28T01:01:01Z\"", "1982-06-28T01:01:01Z");
    }

    private static TestCaseData Case(string name, string token, string? expected)
    {
        return new TestCaseData(token, expected).SetName("{m}(" + name + ")");
    }

    [TestCaseSource(nameof(Tokens))]
    public void AScalarTokenIsReadAsItsString(string token, string? expected)
    {
        NameValueCollection properties = Read($$"""{"before":"a","entry":{{token}},"after":"b"}""");

        properties.AllKeys.Should().Equal(["before", "entry", "after"],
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
        JobDataMap typed = new()
        {
            { "int", 123 },
            { "long", 9_000_000_000L },
            { "double", 12.34 },
            { "decimal", 1.5m },
            { "float", 1.5f },
            { "bool", true },
        };

        JobDataMap asStrings = new();
        asStrings.PutAsString("int", 123);
        asStrings.PutAsString("long", 9_000_000_000L);
        asStrings.PutAsString("double", 12.34);
        asStrings.PutAsString("decimal", 1.5m);
        asStrings.PutAsString("float", 1.5f);
        asStrings.PutAsString("bool", true);

        foreach (IObjectSerializer writer in new IObjectSerializer[] { new SystemTextJsonObjectSerializer(), new NewtonsoftJsonObjectSerializer() })
        {
            NameValueCollection read = serializer.Deserialize<NameValueCollection>(writer.Serialize(typed))!;

            foreach (string key in asStrings.Keys)
            {
                read[key].Should().Be((string) asStrings[key]!, "{0} written by {1}", key, writer.GetType().Name);
            }

            JobDataMap map = new(read.AllKeys.ToDictionary(x => x!, x => (object?) read[x]));
            map.GetInt("int").Should().Be(123);
            map.GetLong("long").Should().Be(9_000_000_000L);
            map.GetDouble("double").Should().Be(12.34);
            map.Get<decimal>("decimal").Should().Be(1.5m);
            map.GetFloat("float").Should().Be(1.5f);
            map.GetBoolean("bool").Should().BeTrue();
        }
    }

    [Test]
    public void TheTextIsTheSameWhateverTheCulture()
    {
        CultureInfo previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fi-FI");
        try
        {
            Read("""{"double":12.34,"exponent":1E+20}""")["double"].Should().Be("12.34",
                "a decimal comma would be text no invariant reader parses back");
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [TestCase("""{"nested":{"one":"1"}}""", "an object", TestName = "{m}(object)")]
    [TestCase("""{"nested":["one"]}""", "an array", TestName = "{m}(array)")]
    public void AValueWithNoStringFormFailsNamingTheSettingAndTheEntry(string json, string kind)
    {
        Action read = () => Read(json);

        JsonSerializationException failure = read.Should().Throw<JsonSerializationException>()
            .Which;
        string message = failure.InnerException.Should().BeOfType<JsonSerializationException>().Which.Message;

        message.Should()
            .Contain("'nested'", "the entry the application has to change")
            .And.Contain(kind)
            .And.Contain("StoreJobDataAsStrings", "the setting, under the name of its typed option")
            .And.Contain("quartz.jobStore.useProperties", "and under its flat key")
            .And.Contain("with the setting off", "and how the map came to hold it");
    }

    /// <summary>
    /// The old reader started its collection over at a nested object, so the entries before it were lost
    /// and the object's members became entries of their own.
    /// </summary>
    [Test]
    public void ANestedObjectIsNeverReadAsTheMapItself()
    {
        Action read = () => Read("""{"before":"a","nested":{"inner":"x"}}""");

        read.Should().Throw<JsonSerializationException>(
            "an inner object's members are not the map's entries, and reading them as such hands a job data it was never given");
    }

    [Test]
    public void APayloadThatIsNotAnObjectIsRefused()
    {
        Action read = () => Read("""["one"]""");

        read.Should().Throw<JsonSerializationException>()
            .Which.InnerException!.Message.Should().Contain("StartArray");
    }

    [Test]
    public void ANullPayloadIsNoMap()
    {
        Read("null").Should().BeNull("null is what both serializers make of a JSON null where a reference was expected");
    }

    [Test]
    public void AMapOfStringsRoundTrips()
    {
        NameValueCollection original = new() { { "where", "home" }, { "count", "5" } };

        NameValueCollection read = serializer.Deserialize<NameValueCollection>(serializer.Serialize(original))!;

        read.AllKeys.Should().Equal(["where", "count"]);
        read["where"].Should().Be("home");
        read["count"].Should().Be("5");
    }

    private NameValueCollection Read(string json) => serializer.Deserialize<NameValueCollection>(Encoding.UTF8.GetBytes(json))!;
}
