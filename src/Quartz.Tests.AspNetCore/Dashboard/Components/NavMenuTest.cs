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

using System.Text.RegularExpressions;

using AngleSharp.Dom;

using Bunit;

using Quartz.Dashboard.Components.Layout;

namespace Quartz.Tests.AspNetCore.Dashboard.Components;

/// <summary>
/// The sidebar: the way back to the application, the Overview at its head, the dashboard's sections under it, and the
/// process that served the page at its foot.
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
    public void NoWayBackIsDrawnUnlessTheApplicationSaysWhere()
    {
        IRenderedComponent<NavMenu> menu = context.Render<NavMenu>();

        menu.FindAll("[data-testid=sidebar-back]").Should().BeEmpty("a dashboard of its own has nothing to go back to");
    }

    /// <summary>
    /// A dashboard inside an application leads back to it from the first row under the brand, named for it (#4506).
    /// </summary>
    [Test]
    public void TheWayBackLeadsToTheApplicationAndNamesIt()
    {
        context.Options.ApplicationPath = "/admin";
        context.Options.ApplicationName = "Fueling admin";

        IRenderedComponent<NavMenu> menu = context.Render<NavMenu>();

        IElement back = menu.Find("[data-testid=sidebar-back]");
        back.GetAttribute("href").Should().Be("/admin");
        back.TextContent.Trim().Should().Be("Back to Fueling admin");
        back.GetAttribute("title").Should().Be("Back to Fueling admin");
        back.QuerySelector("svg")!.GetAttribute("aria-hidden").Should().Be("true", "the words name the link");
        menu.Find(".qz-sidebar-brand").NextElementSibling!.ClassList.Should().Contain("qz-sidebar-back",
            "the way back is the first row under the brand, before the dashboard's own sections");
    }

    [Test]
    public void AnApplicationWithNoNameIsTheApplication()
    {
        context.Options.ApplicationPath = "https://admin.example/ops";

        IRenderedComponent<NavMenu> menu = context.Render<NavMenu>();

        IElement back = menu.Find("[data-testid=sidebar-back]");
        back.GetAttribute("href").Should().Be("https://admin.example/ops", "an absolute address is used as given");
        back.TextContent.Trim().Should().Be("Back to application");
    }

    /// <summary>
    /// On the rail the way back is its arrow, named by its title, and its words stay in the page for a screen reader:
    /// the stylesheet hides them as it hides a visually hidden label.
    /// </summary>
    [Test]
    public void OnTheRailTheWayBackIsItsArrowWithItsNameKept()
    {
        context.Options.ApplicationPath = "/admin";

        IRenderedComponent<NavMenu> menu = context.Render<NavMenu>(parameters => parameters.Add(x => x.Collapsed, true));

        IElement back = menu.Find("[data-testid=sidebar-back]");
        back.GetAttribute("title").Should().Be("Back to application");
        back.QuerySelector(".qz-sidebar-back-text")!.TextContent.Should().Be("Back to application");

        HiddenOnTheRailButRead(".qz-sidebar-back-text");
    }

    /// <summary>
    /// The sidebar's last row names the process that served the page: its machine name, which OpenTelemetry's
    /// <c>host.name</c> and the usual log enrichers record, and in Kubernetes the pod's name. A screenshot of any page
    /// then says which instance it came from (#4506).
    /// </summary>
    [Test]
    public void TheFootNamesTheProcessThatServedThePage()
    {
        IRenderedComponent<NavMenu> menu = context.Render<NavMenu>();

        IElement foot = menu.Find("[data-testid=served-by]");
        foot.TextContent.Trim().Should().Be("Served by " + Environment.MachineName);
        foot.GetAttribute("title").Should().Be("Served by " + Environment.MachineName);
        foot.QuerySelector("svg")!.GetAttribute("aria-hidden").Should().Be("true");
        menu.FindAll("nav ~ [data-testid=served-by]").Should().ContainSingle("it is the last row, under the navigation");
    }

    /// <summary>
    /// On the rail the foot is its server icon, named by its title, and its words stay for a screen reader.
    /// </summary>
    [Test]
    public void OnTheRailTheFootIsItsIconWithItsNameKept()
    {
        IRenderedComponent<NavMenu> menu = context.Render<NavMenu>(parameters => parameters.Add(x => x.Collapsed, true));

        menu.Find("[data-testid=served-by] .qz-sidebar-foot-text").TextContent.Should().Be("Served by " + Environment.MachineName);
        HiddenOnTheRailButRead(".qz-sidebar-foot-text");
    }

    /// <summary>
    /// The stylesheet hides <paramref name="text" /> on the rail, collapsed or below 1024 px, the way a visually hidden
    /// label is hidden: a screen reader still reads it, where the rail's navigation labels are not drawn at all.
    /// </summary>
    private static void HiddenOnTheRailButRead(string text)
    {
        string css = File.ReadAllText(HistoryPageTest.DashboardStylesheet()).Replace("\r\n", "\n", StringComparison.Ordinal);

        string rail = RuleBodies(css, ".qz-sidebar-collapsed " + text).Should().ContainSingle().Subject;
        rail.Should().Contain("clip: rect(0, 0, 0, 0);").And.NotContain("display: none");

        int narrow = css.IndexOf("26. RESPONSIVE", StringComparison.Ordinal);
        string responsive = css[narrow..css.IndexOf("27. Timeline", narrow, StringComparison.Ordinal)];
        RuleBodies(responsive, text).Should().ContainSingle("below 1024 px the sidebar is the rail whatever the toggle says")
            .Which.Should().Contain("clip: rect(0, 0, 0, 0);").And.NotContain("display: none");
    }

    /// <summary>The bodies of the rules whose selector list names <paramref name="selector" />.</summary>
    private static List<string> RuleBodies(string css, string selector)
    {
        return Regex.Matches(css, @"(?m)^((?:[^{}\n]+,\n)*[^{}\n]+)\{([^}]*)\}")
            .Where(rule => rule.Groups[1].Value.Split(',').Any(part => part.Trim() == selector))
            .Select(static rule => rule.Groups[2].Value)
            .ToList();
    }

    [Test]
    public void OnTheRailTheOverviewIsNamedByItsTitle()
    {
        IRenderedComponent<NavMenu> menu = context.Render<NavMenu>(parameters => parameters.Add(x => x.Collapsed, true));

        menu.Find(".qz-sidebar-nav > li a").GetAttribute("title").Should().Be("Overview");
    }
}
