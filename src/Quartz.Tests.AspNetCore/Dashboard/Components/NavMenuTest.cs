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

using AngleSharp.Dom;

using Bunit;

using Quartz.Dashboard.Components.Layout;

namespace Quartz.Tests.AspNetCore.Dashboard.Components;

/// <summary>
/// The sidebar: the Overview at its head, the dashboard's sections under it.
/// </summary>
public class NavMenuTest
{
    private DashboardComponentContext context = null!;

    [SetUp]
    public void SetUp()
    {
        context = new DashboardComponentContext();
        context.WithScheduler();
    }

    [TearDown]
    public void TearDown()
    {
        context.Dispose();
    }

    /// <summary>
    /// The Overview is the menu's first item, named as its page is, with no section label over it: the label read
    /// "Overview" over an item that read "Dashboard" (#4506).
    /// </summary>
    [Test]
    public void TheOverviewStandsAloneAtTheHeadOfTheMenu()
    {
        IRenderedComponent<NavMenu> menu = context.Render<NavMenu>();

        IElement first = menu.Find(".qz-sidebar-nav > li");
        first.ClassList.Should().Contain("qz-nav-item");
        first.QuerySelector(".qz-nav-link-text")!.TextContent.Should().Be("Overview");
        first.QuerySelector("a")!.GetAttribute("href").Should().Be("quartz");
        menu.FindAll(".qz-sidebar-section").Select(static section => section.TextContent.Trim()).Should().Equal(["Management", "Monitoring"]);
    }

    [Test]
    public void OnTheRailTheOverviewIsNamedByItsTitle()
    {
        IRenderedComponent<NavMenu> menu = context.Render<NavMenu>(parameters => parameters.Add(x => x.Collapsed, true));

        menu.Find(".qz-sidebar-nav > li a").GetAttribute("title").Should().Be("Overview");
    }
}
