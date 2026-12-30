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

using Quartz.Dashboard.Components;
using Quartz.Tests.AspNetCore.Dashboard.Support;

namespace Quartz.Tests.AspNetCore.Dashboard;

/// <summary>
/// The address a page writes its filters into, and its own answers that come back late.
/// </summary>
public class PageAddressTest
{
    /// <summary>
    /// A page writes its address only when the browser's says something else, and then replaces the history entry. The
    /// base URI is the application's, or the dashboard's own under a custom path.
    /// </summary>
    [TestCase("https://host/", "https://host/quartz/history", "quartz/history?page=2", "https://host/quartz/history?page=2")]
    [TestCase("https://host/app/", "https://host/app/quartz/history", "quartz/history?page=2", "https://host/app/quartz/history?page=2")]
    [TestCase("https://host/admin/scheduler/", "https://host/admin/scheduler/history", "history?page=2", "https://host/admin/scheduler/history?page=2")]
    public void AnAddressThatDiffersIsWrittenOnce(string baseUri, string uri, string written, string expected)
    {
        LateNavigationManager navigation = new(baseUri, uri);
        PageAddress address = new();

        address.Replace(navigation, written).Should().BeTrue();

        navigation.Navigations.Should().Equal([(expected, true)]);
        address.Replace(navigation, written).Should().BeFalse("the browser is on its way there");
        navigation.Answer();
        address.IsOvertaken(navigation).Should().BeFalse();
        address.Replace(navigation, written).Should().BeFalse("the browser is on the address now");
        navigation.Navigations.Should().ContainSingle();
    }

    [TestCase("https://host/", "https://host/quartz/history?page=2")]
    [TestCase("https://host/", "https://host/Quartz/HISTORY?page=2")]
    public void AnAddressThatAlreadySaysItIsLeft(string baseUri, string uri)
    {
        LateNavigationManager navigation = new(baseUri, uri);

        new PageAddress().Replace(navigation, "quartz/history?page=2").Should().BeFalse();

        navigation.Navigations.Should().BeEmpty();
    }

    /// <summary>Routes ignore case, and names do not.</summary>
    [Test]
    public void AnAddressThatDiffersInTheCaseOfItsQueryIsWritten()
    {
        LateNavigationManager navigation = new("https://host/", "https://host/quartz/jobs?name=nightly");

        new PageAddress().Replace(navigation, "quartz/jobs?name=Nightly").Should().BeTrue();
    }

    [Test]
    public void EveryAnswerButTheNewestIsOvertaken()
    {
        LateNavigationManager navigation = new("https://host/", "https://host/quartz/jobs");
        PageAddress address = new();
        address.IsOvertaken(navigation).Should().BeFalse("nothing has been written");

        address.Replace(navigation, "quartz/jobs?name=d");
        address.IsOvertaken(navigation).Should().BeTrue("the page was only rendered again, and the browser has not answered");
        address.Replace(navigation, "quartz/jobs?name=de");

        navigation.Answer();
        address.IsOvertaken(navigation).Should().BeTrue();
        address.IsOvertaken(navigation).Should().BeTrue("the page can be given its parameters twice for one address");
        navigation.Answer();
        address.IsOvertaken(navigation).Should().BeFalse();
    }

    /// <summary>
    /// A letter typed and taken back: the page writes the address the browser still seems to be on, and the answers name
    /// one address twice.
    /// </summary>
    [Test]
    public void AnAddressWrittenTwiceIsOvertakenTheFirstTimeOnly()
    {
        LateNavigationManager navigation = new("https://host/", "https://host/quartz/jobs?name=de");
        PageAddress address = new();

        address.Replace(navigation, "quartz/jobs?name=dem").Should().BeTrue();
        address.Replace(navigation, "quartz/jobs?name=de").Should().BeTrue("the browser is on its way elsewhere");
        address.Replace(navigation, "quartz/jobs?name=dem").Should().BeTrue();

        List<bool> overtaken = [];
        while (navigation.Answer())
        {
            overtaken.Add(address.IsOvertaken(navigation));
        }

        overtaken.Should().Equal([true, true, false]);
        navigation.Uri.Should().EndWith("jobs?name=dem");
    }

    /// <summary>Back and a link change the page, also while an address of its own is under way.</summary>
    [Test]
    public void AnAddressFromOutsideIsNeverOvertaken()
    {
        LateNavigationManager navigation = new("https://host/", "https://host/quartz/jobs");
        PageAddress address = new();
        address.Replace(navigation, "quartz/jobs?name=d");
        address.Replace(navigation, "quartz/jobs?name=de");

        navigation.Visit("https://host/quartz/jobs?group=reports");
        address.IsOvertaken(navigation).Should().BeFalse();

        navigation.Visit("https://host/quartz/jobs");
        address.IsOvertaken(navigation).Should().BeFalse("what the page was on before it wrote is a change now");
    }
}
