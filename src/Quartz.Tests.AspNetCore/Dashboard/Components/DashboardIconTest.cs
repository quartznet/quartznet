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
using System.Xml.Linq;

using AngleSharp.Dom;

using Bunit;

using Quartz.Dashboard.Components.Layout;
using Quartz.Dashboard.Components.Shared;

namespace Quartz.Tests.AspNetCore.Dashboard.Components;

/// <summary>
/// The dashboard's one icon set: vendored Lucide outlines drawn by <see cref="DashboardIcon" />, decorative beside the
/// words they stand next to, and shipped with their licence.
/// </summary>
public class DashboardIconTest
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
    /// Every icon a component names is one the set has: a name is a string, and a misspelt one draws an empty square
    /// rather than failing the build.
    /// </summary>
    [Test]
    public void EveryIconAComponentNamesExists()
    {
        DirectoryInfo components = new(Path.Combine(ProjectDirectory().FullName, "Components"));
        List<string> named = [];
        foreach (FileInfo file in components.EnumerateFiles("*.razor", SearchOption.AllDirectories))
        {
            string razor = File.ReadAllText(file.FullName);
            IEnumerable<string> values = Regex.Matches(razor, @"<DashboardIcon\b[^>]*?\bName=""((?:[^""@]|@\([^)]*\))*)""")
                .Concat(Regex.Matches(razor, @"<StatCard\b[^>]*?\bIcon=""([^""]*)"""))
                .Select(static match => match.Groups[1].Value);
            foreach (string value in values)
            {
                // A literal name, or each literal of an expression such as @(Collapsed ? "chevron-right" : "chevron-down").
                named.AddRange(value.StartsWith('@')
                    ? Regex.Matches(value, @"""([a-z0-9-]+)""").Select(static match => match.Groups[1].Value)
                    : [value]);
            }
        }

        named.Should().NotBeEmpty("the navigation, the stat cards and the controls draw icons");
        named.Distinct().Should().OnlyContain(name => DashboardIcons.Names.Contains(name),
            "every name a component draws is in DashboardIcons");
    }

    [Test]
    public void AnIconIsDecorativeAndDrawnInTheTextColour()
    {
        IRenderedComponent<DashboardIcon> icon = context.Render<DashboardIcon>(parameters => parameters
            .Add(x => x.Name, "zap")
            .Add(x => x.Class, "qz-nav-icon"));

        IElement svg = icon.Find("svg");
        svg.ClassList.Should().Contain(["qz-icon", "qz-nav-icon"]);
        svg.GetAttribute("aria-hidden").Should().Be("true", "the words beside it say what it shows");
        svg.GetAttribute("focusable").Should().Be("false");
        svg.GetAttribute("stroke").Should().Be("currentColor");
        svg.Children.Should().NotBeEmpty();
    }

    /// <summary>
    /// An application's own document may not link the stylesheet, and an <c>svg</c> with no size is as wide as what holds it.
    /// </summary>
    [Test]
    public void AnIconHasASizeWithoutTheStylesheet()
    {
        IRenderedComponent<DashboardIcon> icon = context.Render<DashboardIcon>(parameters => parameters
            .Add(x => x.Name, "zap"));

        IElement svg = icon.Find("svg");
        svg.GetAttribute("width").Should().Be("16");
        svg.GetAttribute("height").Should().Be("16");
    }

    [Test]
    public void AnUnknownNameDrawsAnEmptyIcon()
    {
        IRenderedComponent<DashboardIcon> icon = context.Render<DashboardIcon>(parameters => parameters
            .Add(x => x.Name, "no-such-icon"));

        IElement svg = icon.Find("svg.qz-icon");
        svg.Children.Should().BeEmpty("a name the set does not have draws nothing, and the page goes on");
        svg.GetAttribute("aria-hidden").Should().Be("true");
    }

    /// <summary>
    /// Each section of the navigation has an icon of its own, hidden from assistive technology beside the section's
    /// name; the toggle that folds the menu to a rail says what it does in words.
    /// </summary>
    [Test]
    public void TheNavigationMenuDrawsOneDistinctIconPerSection()
    {
        IRenderedComponent<NavMenu> menu = context.Render<NavMenu>();

        IReadOnlyList<IElement> links = menu.FindAll("a.qz-nav-link");
        links.Should().HaveCount(12);
        foreach (IElement link in links)
        {
            IElement svg = link.QuerySelector("svg.qz-icon.qz-nav-icon")!;
            svg.Should().NotBeNull($"{link.TextContent.Trim()} has an icon");
            svg.GetAttribute("aria-hidden").Should().Be("true");
            link.QuerySelector(".qz-nav-link-text")!.TextContent.Trim().Should().NotBeEmpty();
        }

        links.Select(link => link.QuerySelector("svg")!.GetAttribute("data-icon")).Should().OnlyHaveUniqueItems(
            "two sections never share a picture: on the 56 px rail the icon is all there is to tell them apart by");

        IElement toggle = menu.Find(".qz-sidebar-toggle");
        toggle.QuerySelector("svg.qz-icon")!.GetAttribute("data-icon").Should().Be("panel-left-close");
        toggle.TextContent.Trim().Should().Be("Collapse navigation", "an icon-only button has its name in words");
    }

    [Test]
    public void AStatCardDrawsTheIconItNames()
    {
        IRenderedComponent<StatCard> card = context.Render<StatCard>(parameters => parameters
            .Add(x => x.Title, "Total Jobs")
            .Add(x => x.Value, "10")
            .Add(x => x.Icon, "package"));

        IElement tile = card.Find(".qz-stat-card-icon");
        tile.QuerySelector("svg.qz-icon")!.GetAttribute("data-icon").Should().Be("package");
        tile.TextContent.Trim().Should().BeEmpty("the tile draws a line icon, not an emoji");
    }

    /// <summary>A toast's kind is said by an icon as well as by its colour, and its close button by its name.</summary>
    [Test]
    public void EveryToastHasTheIconOfItsKind()
    {
        IRenderedComponent<ToastHost> host = context.Render<ToastHost>();

        host.InvokeAsync(() =>
        {
            context.Toasts.Success("saved");
            context.Toasts.Warning("nothing was sent");
            context.Toasts.Error("the scheduler refused");
            context.Toasts.Info("reading");
        }).Wait();

        host.FindAll(".qz-toast .qz-toast-icon").Select(static svg => svg.GetAttribute("data-icon")).Should()
            .BeEquivalentTo(["circle-check", "triangle-alert", "circle-alert", "info"]);
        host.FindAll(".qz-toast-icon").Should().OnlyContain(static svg => svg.Children.Length > 0);
        host.FindAll(".qz-toast-close").Should().OnlyContain(static close => close.GetAttribute("aria-label") == "Dismiss notification");
    }

    /// <summary>
    /// The icons' licence travels with them: Lucide's ISC licence asks for its notice in every copy, and the package is
    /// one, so the notice is packed at its root.
    /// </summary>
    [Test]
    public void TheIconNoticeShipsInThePackage()
    {
        DirectoryInfo project = ProjectDirectory();
        FileInfo notice = new(Path.Combine(project.FullName, "THIRD-PARTY-NOTICES.txt"));
        notice.Exists.Should().BeTrue();
        File.ReadAllText(notice.FullName).Should().Contain("Lucide").And.Contain("ISC License").And.Contain("Cole Bemis",
            "the notice carries Lucide's licence and the Feather licence some of its icons come under");

        XElement packed = XDocument.Load(Path.Combine(project.FullName, "Quartz.Dashboard.csproj"))
            .Descendants("None")
            .Should().ContainSingle(item => (string?) item.Attribute("Include") == "THIRD-PARTY-NOTICES.txt").Subject;
        ((string?) packed.Attribute("Pack")).Should().Be("true");
        ((string?) packed.Attribute("PackagePath")).Should().Be("\\", "the notice sits at the package root, beside the readme");
    }

    private static DirectoryInfo ProjectDirectory()
    {
        return new FileInfo(HistoryPageTest.DashboardStylesheet()).Directory!.Parent!.Parent!;
    }
}
