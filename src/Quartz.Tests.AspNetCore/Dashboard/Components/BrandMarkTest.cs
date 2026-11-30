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
/// and as the two SVG files in the dashboard's assets, the mark the standalone shell links as its icon and the mark with
/// the name beside it. One drawing in all three, in the theme's own colours.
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
    /// The favicon and the mark with the name draw exactly the sidebar's paths, and colour them as the stylesheet's light
    /// and dark themes colour the sidebar's: the text colour for the ring, the brand green for the hand.
    /// </summary>
    [TestCase("quartz-mark.svg")]
    [TestCase("quartz-logo.svg")]
    public void TheFileDrawsTheSidebarsMarkInTheThemesColours(string file)
    {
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

    /// <summary>The mark with the name sets the name as text in the dashboard's own face, not as outlines.</summary>
    [Test]
    public void TheLockupSetsTheNameAsText()
    {
        XElement text = XDocument.Load(AssetPath("quartz-logo.svg")).Root!.Element(Svg + "text")!;

        text.Value.Should().Be("Quartz.NET");
        ((string?) text.Attribute("fill")).Should().Be("currentColor");
        ((string?) text.Attribute("font-family")).Should().StartWith("system-ui, ", "the dashboard's --qz-font-family leads with the platform's UI face");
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

    private static string AssetPath(string file)
    {
        return Path.Combine(ProjectDirectory(), "wwwroot", "img", file);
    }

    private static string ProjectDirectory()
    {
        return new FileInfo(HistoryPageTest.DashboardStylesheet()).Directory!.Parent!.Parent!.FullName;
    }
}
