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

using Newtonsoft.Json;

using Quartz.Converters;

namespace Quartz.Tests.Unit.Simpl;

/// <summary>
/// <c>Quartz.Serialization.Json</c>'s <see cref="NameValueCollectionConverter" /> is public, so a caller
/// outside the job store can hold it in settings of its own: a collection it reads writes back.
/// </summary>
public sealed class NewtonsoftNameValueCollectionConverterTest
{
    private static readonly JsonSerializerSettings Settings = new JsonSerializerSettings
    {
        Converters = { new NameValueCollectionConverter() },
    };

    [TestCase("""{"where":"home","count":"5"}""", TestName = "{m}(strings)")]
    [TestCase("""{"where":"home","count":5}""", TestName = "{m}(converted)")]
    public void ACollectionItReadsIsWrittenBackAsTheObjectItHolds(string json)
    {
        NameValueCollection read = JsonConvert.DeserializeObject<NameValueCollection>(json, Settings);

        string written = JsonConvert.SerializeObject(read, Settings);

        written.Should().Be("""{"where":"home","count":"5"}""",
            "the converter writes the collection it read as an object, not as the array of its keys");
        NameValueCollection again = JsonConvert.DeserializeObject<NameValueCollection>(written, Settings);
        again.AllKeys.Should().Equal(new[] { "where", "count" });
        again["where"].Should().Be("home");
        again["count"].Should().Be("5");
    }
}
