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

namespace Quartz.Tests.AspNetCore.Dashboard.Components;

/// <summary>
/// The Quartz.NET mark, the Q-clock whose tail is the green hand: drawn inline in the sidebar, where it follows the theme,
/// and as the SVG file the standalone shell links as its icon. One drawing in both, in the theme's own colours.
/// </summary>
public class BrandMarkTest
{
    private static readonly XNamespace Svg = "http://www.w3.org/2000/svg";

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
    /// The brand row draws the mark beside the product's name. The mark is decorative, so assistive technology meets the
    /// name once, in words; the ring and the hand take their colours from the stylesheet, so the mark follows the theme.
    /// </summary>
    [Test]
    public void TheSidebarDrawsTheMarkBesideTheName()
    {
        IRenderedComponent<NavMenu> menu = context.Render<NavMenu>();

        IElement brand = menu.Find(".qz-sidebar-brand");
        IElement mark = brand.QuerySelector("svg.qz-brand-mark.qz-sidebar-brand-logo")!;
        mark.Should().NotBeNull("the brand row draws the Quartz.NET mark");
        mark.GetAttribute("aria-hidden").Should().Be("true", "the name beside it says what it is");
        mark.GetAttribute("focusable").Should().Be("false");
        mark.QuerySelector(".qz-brand-mark-hand path:not(.qz-brand-mark-detail)").Should().NotBeNull(
            "the hand, the Q's tail, is drawn in the brand green its group takes");
        mark.QuerySelectorAll("path").Should().OnlyContain(
            static path => path.GetAttribute("fill") == "currentColor" || path.GetAttribute("stroke") == "currentColor",
            "every part takes its colour from the stylesheet: the text colour, or the brand green on the hand's group");

        brand.QuerySelector(".qz-sidebar-brand-text")!.TextContent.Should().Be("Quartz.NET", "the brand's name is unchanged");
    }

    /// <summary>
    /// The favicon draws exactly the sidebar's paths, and colours them as the stylesheet's light and dark themes colour
    /// the sidebar's: the text colour for the ring, the brand green for the hand.
    /// </summary>
    [Test]
    public void TheFaviconDrawsTheSidebarsMarkInTheThemesColours()
    {
        const string file = "quartz-mark.svg";
        IRenderedComponent<NavMenu> menu = context.Render<NavMenu>();
        List<string> inline = menu.Find("svg.qz-brand-mark").QuerySelectorAll("path")
            .Select(static path => Describe(path.ParentElement!.LocalName == "g" ? path.ParentElement.GetAttribute("class") : null, path.GetAttribute))
            .ToList();

        XDocument document = XDocument.Load(AssetPath(file));
        XElement root = document.Root!;
        root.Name.Should().Be(Svg + "svg");
        ((string?) root.Attribute("class")).Should().Be("qz-brand-mark");
        root.Descendants(Svg + "path")
            .Select(static path => Describe(path.Parent!.Name == Svg + "g" ? (string?) path.Parent.Attribute("class") : null, name => (string?) path.Attribute(name)))
            .Should().Equal(inline, $"{file} draws the paths the sidebar draws, in the same order and the same parts");

        string style = root.Element(Svg + "style")!.Value;
        string css = File.ReadAllText(HistoryPageTest.DashboardStylesheet());
        string light = ThemeBlock(css, "light");
        string dark = ThemeBlock(css, "dark");

        int darkRules = style.IndexOf("@media (prefers-color-scheme: dark)", StringComparison.Ordinal);
        darkRules.Should().BePositive("a dark browser gets the dark theme's colours");
        string lightStyle = style[..darkRules];
        string darkStyle = style[darkRules..];
        lightStyle.Should().Contain($".qz-brand-mark {{ color: {Token(light, "--qz-color-text")}; }}")
            .And.Contain($".qz-brand-mark-hand {{ color: {Token(light, "--qz-color-brand")}; }}");
        darkStyle.Should().Contain($".qz-brand-mark {{ color: {Token(dark, "--qz-color-text")}; }}")
            .And.Contain($".qz-brand-mark-hand {{ color: {Token(dark, "--qz-color-brand")}; }}");
    }

    /// <summary>
    /// Drawn as small as a favicon, the return arrow and the ticks would blur into the ring, so the mark drops them there
    /// and keeps the Q and its hand. The file is an image of its own, so its media query asks how large it is drawn.
    /// </summary>
    [Test]
    public void TheFaviconDropsItsDetailAtFaviconSize()
    {
        XElement root = XDocument.Load(AssetPath("quartz-mark.svg")).Root!;

        Regex.Replace(root.Element(Svg + "style")!.Value, @"\s+", " ").Should().Contain(
            "@media (max-width: 23px) { .qz-brand-mark-detail { display: none; } }",
            "16 px drops the detail, 24 px keeps it");
        root.Descendants(Svg + "path").Count(static path => (string?) path.Attribute("class") == "qz-brand-mark-detail")
            .Should().Be(2, "the arrow and the ticks are the detail; the ring and the hand stay at every size");
    }

    /// <summary>
    /// On the rail the brand row shows the mark, and the toggle that expands the menu lies over it unseen. Its hit area is
    /// the whole row, so a pointer resting anywhere on the mark gets the hand and the toggle's title before it is pressed,
    /// and a click anywhere on the row expands the menu, where it used to take the toggle's 32 px centre.
    /// </summary>
    [Test]
    public void OnTheRailTheWholeBrandRowExpandsTheMenu()
    {
        bool? expanded = null;
        IRenderedComponent<NavMenu> menu = context.Render<NavMenu>(parameters => parameters
            .Add(x => x.Collapsed, true)
            .Add(x => x.CollapsedChanged, collapsed => expanded = !collapsed));

        IElement toggle = menu.Find(".qz-sidebar-brand .qz-sidebar-toggle");
        toggle.GetAttribute("title").Should().Be("Expand navigation", "a pointer resting on the rail's mark rests on the toggle");
        toggle.GetAttribute("aria-expanded").Should().Be("false");
        toggle.Click();
        expanded.Should().BeTrue();

        string css = File.ReadAllText(HistoryPageTest.DashboardStylesheet());
        int row = int.Parse(Regex.Match(css, @"--qz-header-height:\s*(\d+)px;").Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        int button = int.Parse(Regex.Match(Rules(css, ".qz-btn-icon").Single(), @"width:\s*(\d+)px;").Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        Rules(css, ".qz-sidebar-collapsed .qz-sidebar-toggle::before").Should().ContainSingle().Which.Should()
            .Contain("content: \"\";").And.Contain("position: absolute;").And.Contain($"inset: -{(row - button) / 2}px;",
                "the toggle's hit area reaches the edges of the brand row it is centred in");
        Rules(css, ".qz-button").Should().ContainSingle().Which.Should().Contain("cursor: pointer;",
            "the whole row shows the hand a button does");
    }

    /// <summary>
    /// Every logo file <c>brand/render.mjs</c> composes from the mark draws the dashboard's paths, in its theme's colours:
    /// the docs' navigation bar and home page, the NuGet icon's source and the GitHub images' sources. The script is run
    /// by hand, so this is what notices a change to the mark it was not run after.
    /// </summary>
    [TestCase("docs/.vuepress/public/quartz-mark.svg", "light")]
    [TestCase("docs/.vuepress/public/quartz-mark-dark.svg", "dark")]
    [TestCase("docs/.vuepress/public/quartz-logo.svg", "light")]
    [TestCase("docs/.vuepress/public/quartz-logo-dark.svg", "dark")]
    [TestCase("brand/nuget-icon.svg", "light")]
    [TestCase("brand/github-avatar.svg", "light")]
    [TestCase("brand/github-social-preview.svg", "light")]
    public void ALogoFileDrawsTheMarkInItsThemesColours(string file, string theme)
    {
        XElement mark = XDocument.Load(RepositoryPath(file)).Descendants()
            .First(static element => (string?) element.Attribute("class") == "qz-brand-mark");

        mark.Descendants(Svg + "path").Select(static path => (string?) path.Attribute("d")).Should().Equal(
            MarkPaths(XDocument.Load(AssetPath("quartz-mark.svg")).Root!), $"{file} draws the dashboard's mark");

        string colours = ThemeBlock(File.ReadAllText(HistoryPageTest.DashboardStylesheet()), theme);
        ((string?) mark.Attribute("color")).Should().Be(Token(colours, "--qz-color-text"), "the ring is the theme's text colour");
        ((string?) mark.Descendants(Svg + "g").Single(static group => (string?) group.Attribute("class") == "qz-brand-mark-hand").Attribute("color"))
            .Should().Be(Token(colours, "--qz-color-brand"), "the hand is the theme's brand green");
    }

    /// <summary>The docs' SVG favicon is the dashboard's, which follows the browser's light or dark theme.</summary>
    [Test]
    public void TheDocsFaviconIsTheDashboardsMark()
    {
        File.ReadAllText(RepositoryPath("docs/.vuepress/public/favicon.svg")).ReplaceLineEndings("\n").Should()
            .Be(File.ReadAllText(AssetPath("quartz-mark.svg")).ReplaceLineEndings("\n"));
    }

    /// <summary>
    /// The icon is the standalone shell's alone. A host that maps the dashboard into a Blazor app of its own renders the
    /// dashboard's layout inside its own document, and keeps its own icon.
    /// </summary>
    [Test]
    public void OnlyTheStandaloneShellLinksAnIcon()
    {
        string components = Path.Combine(ProjectDirectory(), "Components");

        Directory.EnumerateFiles(components, "*.razor", SearchOption.AllDirectories)
            .Where(static file => File.ReadAllText(file).Contains("rel=\"icon\"", StringComparison.Ordinal))
            .Select(static file => Path.GetFileName(file))
            .Should().Equal(["QuartzDashboardApp.razor"], "the layout every host renders links no icon");
    }

    private static string Describe(string? group, Func<string, string?> attribute)
    {
        return string.Join("|", group, attribute("class"), attribute("fill"), attribute("stroke"), attribute("stroke-width"),
            attribute("stroke-linecap"), attribute("stroke-linejoin"), attribute("d"));
    }

    private static List<string> Rules(string css, string selector)
    {
        return Regex.Matches(css, "(?m)^" + Regex.Escape(selector) + @" \{([^}]*)\}")
            .Select(static match => match.Groups[1].Value)
            .ToList();
    }

    private static string ThemeBlock(string css, string theme)
    {
        Match block = Regex.Match(css, @"\.qz-dashboard\[data-theme=""" + theme + @"""\] \{([^{}]*)\}");
        block.Success.Should().BeTrue($"the stylesheet has the explicit {theme} theme");
        return block.Groups[1].Value;
    }

    private static string Token(string body, string name)
    {
        Match token = Regex.Match(body, Regex.Escape(name) + @":\s*(#[0-9a-fA-F]{6})\s*;");
        token.Success.Should().BeTrue($"the theme sets {name} as a six-digit colour");
        return token.Groups[1].Value;
    }

    private static List<string?> MarkPaths(XElement mark)
    {
        return mark.Descendants(Svg + "path").Select(static path => (string?) path.Attribute("d")).ToList();
    }

    private static string RepositoryPath(string file)
    {
        return Path.Combine([Directory.GetParent(ProjectDirectory())!.Parent!.FullName, .. file.Split('/')]);
    }

    private static string AssetPath(string file)
    {
        return Path.Combine(ProjectDirectory(), "wwwroot", "img", file);
    }

    private static string ProjectDirectory()
    {
        return new FileInfo(HistoryPageTest.DashboardStylesheet()).Directory!.Parent!.Parent!.FullName;
    }
}
