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

namespace Quartz.Tests.AspNetCore.Dashboard.Components;

/// <summary>
/// What the stylesheet promises every page: readable colours in every theme, a box that keeps what it positions,
/// stillness for a reader who asks for it, and one size for a table's headings.
/// </summary>
public class DashboardStylesheetTest
{
    /// <summary>A dashboard that is in no other one: the only one that sets anything.</summary>
    private const string OutermostDashboard = ".qz-dashboard:where(:not(.qz-dashboard *))";

    /// <summary>A page in an application's own layout, unless the application draws a dashboard's element around it.</summary>
    private const string OutermostEmbedded = ".qz-embedded:where(:not(.qz-dashboard *))";

    /// <summary>Every colour a page sets text in, which each background it sits on has to carry at 4.5:1.</summary>
    private static readonly string[] TextTokens =
    [
        "--qz-color-text", "--qz-color-text-secondary", "--qz-color-text-muted", "--qz-color-link", "--qz-color-link-hover",
        "--qz-color-primary-text", "--qz-color-success", "--qz-color-warning", "--qz-color-danger", "--qz-color-info", "--qz-color-executing",
        "--qz-color-awaiting"
    ];

    private static readonly string[] Backgrounds =
    [
        "--qz-color-surface", "--qz-color-bg", "--qz-color-surface-alt", "--qz-color-surface-hover", "--qz-color-surface-raised"
    ];

    /// <summary>Text on a fill or on its own tint: buttons, the active navigation item, pills, alerts and badges.</summary>
    private static readonly (string Text, string Background, string Where)[] FillPairs =
    [
        ("--qz-color-text-inverse", "--qz-color-primary", "a primary button"),
        ("--qz-color-text-inverse", "--qz-color-primary-hover", "a hovered primary button"),
        ("--qz-color-text-inverse", "--qz-color-danger-solid", "a danger button"),
        ("--qz-color-text-inverse", "--qz-color-danger-solid-hover", "a hovered danger button"),
        ("--qz-color-primary-text", "--qz-color-primary-light", "the active navigation item and a tonal button"),
        ("--qz-color-success", "--qz-color-success-bg", "a success alert"),
        ("--qz-color-warning", "--qz-color-warning-bg", "a warning alert"),
        ("--qz-color-danger", "--qz-color-danger-bg", "an error alert"),
        ("--qz-color-danger-hover", "--qz-color-danger-bg", "the failing badge"),
        ("--qz-color-info", "--qz-color-info-bg", "an info alert, and History's run badges (Manual, Backfill)"),
        ("--qz-via-api-text", "--qz-color-info-bg", "the Action Log's HTTP API badge"),
        ("--qz-via-mcp-text", "--qz-color-warning-bg", "the Action Log's MCP badge"),
        ("--qz-color-executing", "--qz-color-executing-bg", "an executing pill"),
        ("--qz-color-awaiting", "--qz-color-awaiting-bg", "an awaiting pill")
    ];

    /// <summary>
    /// The default theme, dark by preference and the header's two explicit choices each set every colour token, and
    /// every pair a page draws passes WCAG AA in each: text at 4.5:1 (12 and 13 px text is normal text to WCAG), and a
    /// field's edge, the focus ring and the green of the Quartz.NET mark at 3:1 against what they sit on.
    /// </summary>
    [Test]
    public void ThemeTokensPassAA()
    {
        string css = Stylesheet();

        List<string> themes = [];
        foreach (Match block in Regex.Matches(css, @"([^{}]+)\{([^{}]*)\}"))
        {
            string body = block.Groups[2].Value;
            // A block that declares the colours, not a rule that uses them, nor the one that pairs those of two others.
            if (!body.Contains("--qz-color-text:", StringComparison.Ordinal) || body.Contains("light-dark(", StringComparison.Ordinal))
            {
                continue;
            }

            string theme = block.Groups[1].Value.Trim();
            themes.Add(theme);

            foreach (string text in TextTokens)
            {
                foreach (string background in Backgrounds)
                {
                    Contrast(Token(body, text), Token(body, background)).Should().BeGreaterThanOrEqualTo(4.5,
                        $"{text} is text on {background} in {theme}");
                }
            }

            foreach ((string text, string background, string where) in FillPairs)
            {
                Contrast(Token(body, text), Token(body, background)).Should().BeGreaterThanOrEqualTo(4.5,
                    $"{text} on {background} is {where} in {theme}");
            }

            foreach (string background in new[] { "--qz-color-surface", "--qz-color-bg" })
            {
                Contrast(Token(body, "--qz-color-border-control"), Token(body, background)).Should().BeGreaterThanOrEqualTo(3,
                    $"a field's edge is what shows where to type, on {background} in {theme}");
            }

            foreach (string background in Backgrounds.Concat(["--qz-color-primary-light", "--qz-color-primary-soft"]))
            {
                Contrast(Token(body, "--qz-color-focus"), Token(body, background)).Should().BeGreaterThanOrEqualTo(3,
                    $"the focus ring shows where focus is, on {background} in {theme}: a surface, or a selected item's tint");
            }

            // The checkbox's fill and a filled button's are the primary blue, which has to stand out from whatever it
            // fills on, at 3:1 for a control's part (1.4.11): every surface a page or a dialog has.
            foreach (string background in Backgrounds)
            {
                Contrast(Token(body, "--qz-color-primary"), Token(body, background)).Should().BeGreaterThanOrEqualTo(3,
                    $"a checked box and a filled button are --qz-color-primary on {background} in {theme}");
            }

            // The Quartz.NET mark's hand and ticks are the brand green, a graphic beside the text-coloured ring that has to
            // stand out from whatever it is drawn on at 3:1: the sidebar's surface, and any other a page gives it.
            foreach (string background in Backgrounds)
            {
                Contrast(Token(body, "--qz-color-brand"), Token(body, background)).Should().BeGreaterThanOrEqualTo(3,
                    $"the mark's green hand is --qz-color-brand on {background} in {theme}");
            }
        }

        themes.Should().HaveCount(4, "light, dark by preference, and the two explicit theme choices each set the colours");
        css.Should().Contain("color: var(--qz-via-api-text);").And.Contain("color: var(--qz-via-mcp-text);",
            "the Action Log's Via badges take the text colours checked above");
        Rules(css, ".qz-run-badge").Should().ContainSingle().Which.Should()
            .Contain("background-color: var(--qz-color-info-bg);").And.Contain("color: var(--qz-color-info);",
                "History's run badges are 12 px text on the info tint, the pair checked above; on the old tokens they were 4.24:1 in light and 3.13:1 in dark");
        Rules(css, ".qz-brand-mark-hand").Should().ContainSingle().Which.Should().Contain("color: var(--qz-color-brand);",
            "the mark's hand and ticks take the brand green checked above");
    }

    /// <summary>
    /// A page in an application's own layout is light or dark as the application is: each colour is a pair of the two
    /// themes', chosen by the <c>color-scheme</c> that the page inherits. The pairs are the colours checked above.
    /// </summary>
    [Test]
    public void APageInAnApplicationsLayoutPairsTheTwoThemes()
    {
        string css = Stylesheet();
        Match block = Regex.Match(css, @"@supports \(color: light-dark\([^{]*\{\s*\.qz-embedded\[data-theme=""system""\]:where\(:not\(\.qz-dashboard \*\)\) \{([^}]*)\}");
        block.Success.Should().BeTrue("a browser without light-dark() keeps the colours of the visitor's system");
        string paired = block.Groups[1].Value;
        paired.Should().Contain("color-scheme: inherit;", "the application's decides, not the light one every dashboard starts with");

        Dictionary<string, string> light = Tokens(Rules(css, ".qz-dashboard[data-theme=\"light\"]:where(:not(.qz-dashboard *))").Single());
        Dictionary<string, string> dark = Tokens(Rules(css, ".qz-dashboard[data-theme=\"dark\"]:where(:not(.qz-dashboard *))").Single());
        Dictionary<string, string> pairs = Tokens(paired);

        pairs.Keys.Should().BeEquivalentTo(light.Keys, "a token left out keeps the colour of the visitor's system");
        foreach ((string token, string pair) in pairs)
        {
            if (token.StartsWith("--qz-icon-", StringComparison.Ordinal))
            {
                string stroke = "#" + Regex.Match(pair, "stroke='%23([0-9a-f]{6})'").Groups[1].Value;
                Contrast(stroke, light["--qz-color-surface"]).Should().BeGreaterThanOrEqualTo(3, $"{token} is one grey for both");
                Contrast(stroke, dark["--qz-color-surface"]).Should().BeGreaterThanOrEqualTo(3, $"{token} is one grey for both");
                continue;
            }

            const string Pair = @"light-dark\((#\w+|rgba\([^)]*\)), (#\w+|rgba\([^)]*\))\)";
            Regex.Replace(pair, Pair, "$1").Should().Be(light[token], $"{token} is the light theme's in a light application");
            Colours(Regex.Replace(pair, Pair, "$2")).Should().Equal(Colours(dark[token]), $"{token} has the dark theme's colours in a dark one");
        }

        static Dictionary<string, string> Tokens(string body) => Regex.Matches(body, @"(?m)^\s*(--qz-[\w-]+): (.*);\s*$")
            .ToDictionary(static token => token.Groups[1].Value, static token => token.Groups[2].Value);

        static List<string> Colours(string value) => Regex.Matches(value, @"#\w+|rgba\([^)]*\)").Select(static colour => colour.Value).ToList();
    }

    /// <summary>
    /// Blue text is <c>--qz-color-primary-text</c>. <c>--qz-color-primary</c> is the blue of fills and edges, 3:1 and no more
    /// in dark, so a rule that set text in it would pass <see cref="ThemeTokensPassAA" /> and still fail AA on the page.
    /// </summary>
    [Test]
    public void BlueTextIsPrimaryText()
    {
        string css = Regex.Replace(Stylesheet(), @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);

        Regex.Matches(css, @"(?<![-\w])color:\s*var\(--qz-color-primary\)").Should().BeEmpty(
            "text in blue takes --qz-color-primary-text, which reads at 4.5:1 or more on every background");
    }

    /// <summary>
    /// The stylesheet styles nothing outside the dashboard but one rule: the host's body loses the browser's 8 px margin
    /// while a dashboard that fills the window is its child, else the window scrolls 16 px past it. A page in the host's
    /// own layout fills no window. At no specificity, so a host's own rule for its body wins.
    /// </summary>
    [Test]
    public void TheOnlyRuleOutsideTheDashboardZeroesTheBodyMarginUnderIt()
    {
        string css = Regex.Replace(Stylesheet(), @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);

        List<string> outside = Regex.Matches(css, @"([^{}]+)\{([^{}]*)\}")
            .Select(static rule => (Selector: Regex.Replace(rule.Groups[1].Value.Trim(), @"\s+", " "), Body: rule.Groups[2].Value))
            .Where(static rule => Regex.IsMatch(rule.Selector, @"(^|[\s,>(])(html|body|:root)\b"))
            .Select(static rule => rule.Selector + " {" + Regex.Replace(rule.Body.Trim(), @"\s+", " ") + "}")
            .ToList();

        outside.Should().Equal([":where(body:has(> .qz-dashboard:not(.qz-embedded))) {margin: 0;}"],
            "the host's document is the host's, but for the margin around a dashboard that fills the window");
    }

    /// <summary>
    /// A visually hidden label (<c>.qz-sr-only</c>) is absolutely positioned, so it belongs to its nearest positioned
    /// ancestor. With none, the Agenda's thousand of them belonged to the window: the document grew 69,000 px tall, the
    /// window took a scrollbar of its own and the header wrapped at 1440 px. Each scroller holds what it scrolls, so a
    /// label scrolls with the row it labels, and the dashboard's own box holds whatever is positioned outside them.
    /// </summary>
    [TestCase(".qz-content", "overflow-y: auto;")]
    [TestCase(".qz-sidebar", "overflow-y: auto;")]
    [TestCase(".qz-table-scroll", "overflow-x: auto;")]
    [TestCase(".qz-triggers-listing", "overflow-x: auto;")]
    [TestCase(".qz-calendar-year-scroll", "overflow-x: auto;")]
    [TestCase(OutermostDashboard, "overflow: hidden;")]
    public void TheDashboardContainsWhatItPositions(string selector, string overflow)
    {
        Rules(Stylesheet(), selector).Should().Contain(body => body.Contains(overflow, StringComparison.Ordinal)
                && body.Contains("position: relative;", StringComparison.Ordinal),
            $"{selector} clips or scrolls what is inside it, so it is the containing block of what it holds too");
    }

    /// <summary>
    /// In an application's layout every page brings a <c>.qz-dashboard</c> of its own. One the application draws around the
    /// pages has set the theme, the tokens and the size already, so the page's sets nothing of that inside it. It is told apart at
    /// no specificity: an application's rule for <c>.qz-dashboard</c> wins as before.
    /// </summary>
    [Test]
    public void ADashboardInsideAnotherSetsNothing()
    {
        string css = Regex.Replace(Stylesheet(), @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);

        List<string> own = Regex.Matches(css, @"([^{}]+)\{[^{}]*\}")
            .SelectMany(static rule => rule.Groups[1].Value.Split(',').Select(static selector => selector.Trim()))
            .Where(static selector => Regex.IsMatch(selector, @"^\.qz-(dashboard|embedded)(\[[^\]]*\]|:has\(.*?\))?(:where\(.*\))?$"))
            .ToList();

        own.Should().Equal(
        [
            OutermostDashboard,
            OutermostDashboard,
            ".qz-dashboard[data-theme=\"light\"]:where(:not(.qz-dashboard *))",
            ".qz-dashboard[data-theme=\"dark\"]:where(:not(.qz-dashboard *))",
            ".qz-embedded[data-theme=\"system\"]:where(:not(.qz-dashboard *))",
            OutermostDashboard,
            OutermostEmbedded,
            ".qz-embedded",
            ".qz-embedded:has(.qz-page-timeline):where(:not(.qz-dashboard *))"
        ], "the four theme blocks and the one that pairs them, the root and what an application's layout changes of it; the bare one is the column");
    }

    /// <summary>
    /// A page in an application's layout is as tall as it is, and the application scrolls it. Its one column has no minimum
    /// width, so a wide listing scrolls in its card and takes nothing from the application's sidebar.
    /// </summary>
    [Test]
    public void APageInAnApplicationsLayoutTakesTheRoomItIsGiven()
    {
        string css = Stylesheet();

        Rules(css, OutermostEmbedded).Should().ContainSingle().Which.Should()
            .Contain("height: auto;").And.Contain("overflow: visible;");
        Rules(css, ".qz-embedded").Should().ContainSingle("an application that draws a dashboard's element itself has a sidebar too").Which.Should()
            .Contain("display: grid;").And.Contain("grid-template-columns: minmax(0, 1fr);");
        css.IndexOf("\n" + OutermostEmbedded, StringComparison.Ordinal).Should().BeGreaterThan(css.LastIndexOf("\n" + OutermostDashboard, StringComparison.Ordinal),
            "the two are as specific, so the later one decides the height");
    }

    /// <summary>
    /// Beside an application's sidebar a page is as narrow as a phone's. A name is what a row is read by, so it is not what
    /// gives way: Agenda's title and the Timeline's triggers had one letter a line.
    /// </summary>
    [Test]
    public void ANarrowPageKeepsItsTitleAndItsNamesWhole()
    {
        string css = Stylesheet();

        Rules(css, ".qz-page-header-title").Should().ContainSingle().Which.Should().Contain("flex-wrap: wrap;",
            "what stands beside the title goes under it first");
        css.Should().MatchRegex(@"@container timeline \(max-width: 36rem\) \{\s*\.qz-timeline-columns \{\s*grid-template-columns: repeat\(5, minmax\(0, 1fr\)\);[^@]*\.qz-timeline-field-name \{\s*grid-column: 1 / -1;",
            "a trigger's name has a line of its own over its five fields");
    }

    /// <summary>
    /// The sticky bars and headers stand above what scrolls under them, and in an application's layout stood above its own
    /// sticky header as well.
    /// </summary>
    [Test]
    public void WhatStacksItsOwnPartsKeepsThemToItself()
    {
        string css = Regex.Replace(Stylesheet(), @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);

        css.Should().MatchRegex(@"\.qz-agenda,\s*\.qz-timeline,\s*\.qz-items-scroll \{\s*isolation: isolate;\s*\}");
        Regex.Matches(css, @"([^{}]+)\{[^{}]*position: sticky;[^{}]*\}").Select(static rule => rule.Groups[1].Value.Trim())
            .Should().Equal([".qz-items-scroll > .qz-items-table thead th", ".qz-agenda-selection-bar", ".qz-timeline-sticky"],
                "each of them is in one of the three above; a new one needs one too");
        foreach (string bar in new[] { ".qz-agenda-selection-bar", ".qz-timeline-sticky" })
        {
            Rules(css, bar).Should().Contain(static body => body.Contains("top: var(--qz-sticky-top, 0px);", StringComparison.Ordinal),
                $"{bar} scrolls with the application's document, and stops under the header the application says it has");
        }

        Rules(css, ".qz-content").Should().Contain(static body => body.Contains("--qz-sticky-top: 0px;", StringComparison.Ordinal),
            "the dashboard's own layout scrolls inside itself, under no header of the application");
    }

    /// <summary>
    /// A reader whose system asks for less motion gets none: no transitions, no slide or fade, and the spinner slowed
    /// rather than stopped, so a wait still reads as one.
    /// </summary>
    [Test]
    public void ReducedMotionIsHonoured()
    {
        Match block = Regex.Match(Stylesheet(), @"@media \(prefers-reduced-motion: reduce\) \{(.*?)\n\}", RegexOptions.Singleline);
        block.Success.Should().BeTrue("the stylesheet answers prefers-reduced-motion");

        string body = block.Groups[1].Value;
        body.Should().Contain(".qz-dashboard *,", "everything inside the dashboard is covered")
            .And.Contain("animation-duration: 0.01ms !important;")
            .And.Contain("transition-duration: 0.01ms !important;");
        body.Should().MatchRegex(@"\.qz-dashboard \.qz-spinner \{[^}]*animation-iteration-count: infinite !important;",
            "the spinner keeps turning, slowly");
    }

    /// <summary>
    /// A table's headings are all the size the head rule gives them. A column rule that sizes its cells' text sizes its
    /// cells only: one written for both made Last run and Next fire a size larger than the headings beside them.
    /// </summary>
    [Test]
    public void TableHeadingsAreOneSize()
    {
        string css = Regex.Replace(Stylesheet(), @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);
        string[] headRule = [".qz-table-header th", ".qz-table thead th"];

        List<string> offenders = [];
        foreach (Match rule in Regex.Matches(css, @"([^{}]+)\{([^{}]*)\}"))
        {
            if (!Regex.IsMatch(rule.Groups[2].Value, @"(^|[\s;])font-size:"))
            {
                continue;
            }

            foreach (string selector in rule.Groups[1].Value.Split(',').Select(static part => Regex.Replace(part.Trim(), @"\s+", " ")))
            {
                string last = selector.Split(' ', '>', '+', '~').Last(static part => part.Length > 0);
                bool heading = last == "th" || Regex.IsMatch(last, @"^th[.:\[]");
                if (heading && !selector.Contains("tbody", StringComparison.Ordinal) && !selector.Contains("::", StringComparison.Ordinal)
                    && !headRule.Contains(selector))
                {
                    offenders.Add(selector);
                }
            }
        }

        offenders.Should().BeEmpty("only the head rule sizes a column heading");
    }

    /// <summary>
    /// A danger button's focus ring is the focus colour, as every control's is. Only a filled blue button's is the text
    /// colour, where a blue ring off a blue button would read as its halo; on a red button the text colour of the dark
    /// theme drew a near-white ring that read as part of the button.
    /// </summary>
    [Test]
    public void ADangerButtonsFocusRingIsTheFocusColour()
    {
        string css = Regex.Replace(Stylesheet(), @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);

        List<string> textRings = Regex.Matches(css, @"([^{}]+)\{([^{}]*)\}")
            .Where(static rule => rule.Groups[2].Value.Contains("outline-color: var(--qz-color-text);", StringComparison.Ordinal))
            .SelectMany(static rule => rule.Groups[1].Value.Split(',').Select(static selector => selector.Trim()))
            .ToList();

        textRings.Should().BeEquivalentTo([".qz-btn-primary:focus-visible", ".qz-button-primary:focus-visible"],
            "only a filled blue button draws its ring in the text colour");
        css.Should().MatchRegex(@"\.qz-btn:focus-visible,\s*\.qz-button:focus-visible \{\s*outline: 2px solid var\(--qz-color-focus\);",
            "a danger button keeps the ring every button has");
    }

    /// <summary>
    /// The page header keeps every title at one height: a first row of a fixed height that the title and the actions are
    /// centred in, and a description under the title rather than beside it. The Timeline's page, whose content panel has no
    /// top inset so its axis can pin under the header, insets itself as deep, so its title is where every other one is.
    /// </summary>
    [Test]
    public void EveryTitleSitsAtOneHeight()
    {
        string css = Stylesheet();

        Rules(css, ".qz-page-header").Should().ContainSingle().Which.Should()
            .Contain("display: grid;").And.Contain("grid-template-rows: minmax(36px, auto);").And.Contain("align-items: center;");
        Rules(css, ".qz-page-header-title").Should().ContainSingle().Which.Should().Contain("grid-row: 1;");
        Rules(css, ".qz-page-header-actions").Should().ContainSingle().Which.Should().Contain("grid-row: 1;",
            "Last updated and Refresh share the title's row");
        Rules(css, ".qz-page-header-below").Should().ContainSingle().Which.Should().Contain("grid-row: 2;",
            "a description or a way back goes under the title");
        Rules(css, ".qz-content").Should().Contain(body => body.Contains("padding: var(--qz-space-lg);", StringComparison.Ordinal)
                && body.Contains("scrollbar-gutter: stable;", StringComparison.Ordinal),
            "the scrollbar's room is kept on a page too short to scroll, so the content's right edge does not move between pages");
        Rules(css, ".qz-page-timeline").Should().ContainSingle().Which.Should().Contain("padding-top: var(--qz-space-lg);",
            "the Timeline's title is at the height of every other page's, 16 px lower than it was");
    }

    /// <summary>
    /// Every page of the dashboard draws its title with PageHeader, so the title, the description and the actions are in
    /// the same places on all of them, and marks its main content, which <see cref="PageAnatomyTest" /> counts.
    /// </summary>
    [Test]
    public void EveryPageDrawsItsTitleWithThePageHeader()
    {
        string pages = Path.Combine(Path.GetDirectoryName(HistoryPageTest.DashboardStylesheet())!, "..", "..", "Components", "Pages");
        List<string> files = Directory.EnumerateFiles(pages, "*.razor", SearchOption.AllDirectories)
            .Where(static file => File.ReadAllText(file).StartsWith("@page", StringComparison.Ordinal))
            .ToList();

        files.Should().HaveCount(16, "the sixteen pages the sidebar and the listings link to");
        files.Where(static file => !File.ReadAllText(file).Contains("<PageHeader ", StringComparison.Ordinal))
            .Select(Path.GetFileName).Should().BeEmpty("each page's title is the PageHeader's");
        files.Where(static file => Regex.IsMatch(File.ReadAllText(file), @"<h1[\s>]"))
            .Select(Path.GetFileName).Should().BeEmpty("no page draws a title of its own");
        files.Where(static file => !Regex.IsMatch(File.ReadAllText(file), @"data-qz-main|\bMain=""true"""))
            .Select(Path.GetFileName).Should().BeEmpty("each page marks its main content, or what stands in for it (maintainers/dashboard-ui.md)");
    }

    /// <summary>
    /// Below 1400 px, where the sidebar left the header too narrow for the scheduler, the search, the time zone and the
    /// theme in one row, the time zone and the theme go behind a settings button whose panel is drawn only while it is
    /// open, so the header is one row, as tall as the brand row, at 1280 and at 1024.
    /// </summary>
    [Test]
    public void TheHeaderKeepsToOneRowAtEveryDesktopWidth()
    {
        string css = Stylesheet();

        css.Should().MatchRegex(@"(?m)^\.qz-header-settings > \.qz-header-settings-toggle,\s*\.qz-header-settings > \.qz-header-settings-backdrop \{\s*display: none;",
            "from 1400 px the controls sit in the header and the button is not drawn");

        Match compact = Regex.Match(css, @"@media \(max-width: 1399px\) \{(.*?)\n\}", RegexOptions.Singleline);
        compact.Success.Should().BeTrue("below 1400 px the header is compact");
        string body = compact.Groups[1].Value;
        body.Should().MatchRegex(@"\.qz-header-settings > \.qz-header-settings-toggle \{\s*display: inline-flex;", "the settings button is drawn");
        body.Should().MatchRegex(@"\.qz-header-settings > \.qz-header-right \{[^}]*display: none;[^}]*position: absolute;",
            "the time zone and the theme leave the header's row, as a panel");
        body.Should().MatchRegex(@"\.qz-header-settings-open > \.qz-header-right \{\s*display: flex;", "the panel shows while it is open");
        body.Should().MatchRegex(@"\.qz-header-settings-open > \.qz-header-settings-backdrop \{[^}]*position: fixed;[^}]*inset: 0;",
            "a click beside the open panel lands on its backdrop, which closes it");
    }

    /// <summary>
    /// The Overview's seven cards fill two rows, four over three, where a grid of four columns left an empty slot under
    /// the fourth card; and with no failing job, the day's runs start at the top of their column, level with
    /// "No job is failing.", rather than a row below it.
    /// </summary>
    [Test]
    public void TheOverviewLeavesNoHoles()
    {
        string css = Stylesheet();

        Rules(css, ".qz-grid.qz-stat-grid-overview").Should().ContainSingle().Which.Should()
            .Contain("grid-template-columns: repeat(12, minmax(0, 1fr));");
        Rules(css, ".qz-stat-grid-overview > *").Should().Contain(body => body.Contains("grid-column: span 3;", StringComparison.Ordinal),
            "the first four take a quarter each");
        Rules(css, ".qz-stat-grid-overview > :nth-child(n+5)").Should().Contain(body => body.Contains("grid-column: span 4;", StringComparison.Ordinal),
            "the last three take a third each, so their row is full too");

        Regex.Matches(css, @"\.qz-needs-attention-columns:has\(([^)]*)\)").Select(static match => match.Groups[1].Value).Distinct()
            .Should().Equal(["> .qz-needs-attention-failing > .qz-table-scroll"],
                "the failing line takes a row of its own only above a table of failing jobs");
    }

    /// <summary>
    /// A key-value table's label sits on its value's first line, a key badge's included, where a label at the top of a
    /// row a badge made taller sat above the badge's text. A key that is a link, as a listing's are, is underlined on
    /// hover only, and its focus ring is drawn inside it, where the badge, which clips what overflows it, would cut one
    /// drawn outside.
    /// </summary>
    [Test]
    public void KeysLineUpAndUnderlineOnlyOnHover()
    {
        string css = Stylesheet();

        css.Should().MatchRegex(@"\.qz-table:not\(:has\(> thead\)\) > tbody > tr > th,\s*\.qz-table:not\(:has\(> thead\)\) > tbody > tr > td \{\s*vertical-align: baseline;",
            "a label and its value share a baseline in every table that has no head");
        Rules(css, ".qz-key-badge-link").Should().ContainSingle().Which.Should().Contain("text-decoration: none;");
        Rules(css, ".qz-key-badge-link:hover").Should().ContainSingle().Which.Should().Contain("text-decoration: underline;");
        Rules(css, ".qz-key-badge").Should().ContainSingle().Which.Should().Contain("overflow: hidden;");
        Rules(css, ".qz-key-badge-link:focus-visible").Should().ContainSingle().Which.Should().Contain("outline-offset: -2px;");
        Rules(css, ".qz-agenda-table td.qz-agenda-col-key .qz-key-badge-value").Should().ContainSingle().Which.Should()
            .NotContain("text-decoration", "the Agenda's keys were underlined all the time");
    }

    /// <summary>
    /// The four result fills of the run chart and the Timeline stay apart for every reader, in every theme, pair by pair:
    /// any two results touch in a column when the ones between them have no run. Measured as the dataviz validator does:
    /// OKLab distance ×100 under Machado et al.'s protanopia and deuteranopia at full severity (8 or more), under normal
    /// vision (15 or more), and 3:1 against the surface and every Timeline lane: the surface with 8 % of a state's colour,
    /// as the lane rule mixes it. Succeeded on cancelled was 3.6 for protanopia in light; light's cancelled was 2.78:1 on the
    /// tinted lanes and dark's failed 2.94:1.
    /// </summary>
    [Test]
    public void TheResultFillsStayApartForColourBlindReaders()
    {
        string css = Stylesheet();
        string[] results = ["failed", "cancelled", "skipped", "succeeded"];
        string[] laneTints = [.. Regex.Matches(css, @"--qz-timeline-lane-tint: var\((--qz-color-[a-z-]+)\);")
            .Select(static match => match.Groups[1].Value).Distinct()];
        laneTints.Should().BeEquivalentTo(["--qz-color-surface", "--qz-color-warning", "--qz-color-danger", "--qz-color-text-muted",
            "--qz-color-awaiting", "--qz-color-executing"], "the plain lane and the five states' tints");
        Rules(css, ".qz-timeline-trigger-track").Single().Should().Contain(
            "color-mix(in srgb, var(--qz-timeline-lane-tint) 8%, var(--qz-color-surface))", "the mix the lanes below are worked out as");

        int themes = 0;
        foreach (Match block in Regex.Matches(css, @"([^{}]+)\{([^{}]*)\}"))
        {
            string body = block.Groups[2].Value;
            if (!body.Contains("--qz-color-text:", StringComparison.Ordinal) || body.Contains("light-dark(", StringComparison.Ordinal))
            {
                continue;
            }

            themes++;
            string theme = block.Groups[1].Value.Trim();
            string surface = Token(body, "--qz-color-surface");
            string[] fills = [.. results.Select(result => Token(body, "--qz-chart-" + result))];

            for (int i = 0; i < fills.Length; i++)
            {
                foreach (string tint in laneTints)
                {
                    string lane = Mix(Token(body, tint), 0.08, surface);
                    Contrast(fills[i], lane).Should().BeGreaterThanOrEqualTo(3, $"{results[i]} is a run on the lane tinted {tint} ({lane}) in {theme}");
                }

                for (int j = i + 1; j < fills.Length; j++)
                {
                    string pair = $"{results[i]} and {results[j]} in {theme}";
                    ColourVision.DeltaE(fills[i], fills[j], null).Should().BeGreaterThanOrEqualTo(15, pair + ", with full colour vision");
                    ColourVision.DeltaE(fills[i], fills[j], ColourVision.Protan).Should().BeGreaterThanOrEqualTo(8, pair + ", for protanopia");
                    ColourVision.DeltaE(fills[i], fills[j], ColourVision.Deutan).Should().BeGreaterThanOrEqualTo(8, pair + ", for deuteranopia");
                }
            }
        }

        themes.Should().Be(4);
        foreach (string result in results)
        {
            Rules(css, ".qz-run-" + result).Should().ContainSingle().Which.Should().Contain($"background-color: var(--qz-chart-{result});",
                "a segment and its legend swatch share the rule, so the swatch is the fill");
            Rules(css, ".qz-timeline-bar-" + result).Should().ContainSingle().Which.Should().Contain($"background: var(--qz-chart-{result});",
                "the Timeline's runs wear the same fills, not the status text colours");
        }
    }

    /// <summary>
    /// The Timeline's group, job and trigger names are drawn as a key badge is, where they were three pills of three
    /// colours of the Timeline's own; a name too long for its column wraps rather than being cut, and a link takes the
    /// link colour on hover, where it was cyan and grey-white.
    /// </summary>
    [Test]
    public void TheTimelinesNamesAreKeyBadges()
    {
        string css = Stylesheet();

        string chip = Rules(css, ".qz-timeline-chip").Should().ContainSingle().Subject;
        string badge = Rules(css, ".qz-key-badge").Single() + Rules(css, ".qz-key-badge-value").Single();
        foreach (string declaration in new[]
                 {
                     "border: 1px solid var(--qz-color-border);", "border-radius: var(--qz-radius-sm);",
                     "background-color: var(--qz-color-surface-alt);", "color: var(--qz-color-text);",
                     "font-family: var(--qz-font-mono);", "font-size: var(--qz-font-size-xs);"
                 })
        {
            badge.Should().Contain(declaration);
            chip.Should().Contain(declaration, "the Timeline's names are the key badge's");
        }

        chip.Should().Contain("white-space: normal;").And.Contain("overflow-wrap: anywhere;").And.NotContain("ellipsis",
            "a key is never cut short");
        Rules(css, "a.qz-timeline-chip:hover").Should().ContainSingle().Which.Should().Contain("color: var(--qz-color-link-hover);");
        Rules(css, ".qz-timeline-meta-value").Should().ContainSingle().Which.Should().Contain("font-size: var(--qz-font-size-xs);",
            "the schedule and the times were 10.4 px");

        css.Should().NotContain("--qz-timeline-badge").And.NotContain("--qz-timeline-time",
            "the Timeline has no colours of its own");
        TimelineSection(css).Should().NotMatchRegex("#[0-9a-fA-F]{3,6}\\b", "every colour on the Timeline is a theme token");
    }

    /// <summary>
    /// A lane is the surface the fills were checked on; a lane whose trigger is in a state of note takes the state's colour
    /// at 8 % over it, where the dark theme drew the executing tint as a violet band at 10–14 %. An upcoming fire is the
    /// muted text colour, and the axis's first and last labels stand inside the card's edges.
    /// </summary>
    [Test]
    public void TheTimelinesLanesAreQuietAndItsLabelsClearTheEdges()
    {
        string css = Stylesheet();

        string lane = Rules(css, ".qz-timeline-trigger-track").Should().ContainSingle().Subject;
        lane.Should().Contain("--qz-timeline-lane-tint: var(--qz-color-surface);")
            .And.Contain("background-color: color-mix(in srgb, var(--qz-timeline-lane-tint) 8%, var(--qz-color-surface));");

        List<string> states = Regex.Matches(css, @"(?m)^[^{}]*\.qz-timeline-row-state-[^{}]*\{([^}]*)\}").Select(static rule => rule.Groups[1].Value).ToList();
        states.Should().HaveCount(5).And.OnlyContain(body => Regex.IsMatch(body.Trim(), @"^--qz-timeline-lane-tint: var\(--qz-color-[a-z-]+\);$"),
            "a state picks the tint and nothing else, so no state paints a band of its own");

        Rules(css, ".qz-timeline-upcoming").Should().ContainSingle().Which.Should().Contain("border-bottom: 7px solid var(--qz-color-text-muted);");
        Rules(css, ".qz-timeline-tick-start").Should().ContainSingle().Which.Should().Contain("transform: translateX(var(--qz-space-sm));");
        Rules(css, ".qz-timeline-tick-end").Should().ContainSingle().Which.Should().Contain("transform: translateX(calc(-100% - var(--qz-space-sm)));");
    }

    /// <summary>
    /// The Timeline's filter card starts where Triggers' and History's do: the page kept a gap of its own, 8 px where
    /// every page has 16, and took the 4 px from under the title, so its card sat 12 px higher.
    /// </summary>
    [Test]
    public void TheTimelinesCardStartsWhereEveryPagesDoes()
    {
        string css = Regex.Replace(Stylesheet(), @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);

        Rules(css, ".qz-page-timeline").Should().ContainSingle().Which.Should().NotContain("gap:");
        Regex.Matches(css, @"(?m)^\.qz-page-timeline > \.qz-page-header").Should().BeEmpty("the title row keeps the margin every page's has");
    }

    /// <summary>
    /// The Triggers listing's Execution Group column is 128 px wide, and its badge, an inline flex box, cannot shrink below
    /// its longest word: a group name with no break point ran into Details (<c>emailnotificationsandreports</c> by 88 px at
    /// 1440). The name wraps inside the column instead.
    /// </summary>
    [Test]
    public void ALongExecutionGroupStaysInItsColumn()
    {
        Rules(Stylesheet(), ".qz-triggers-table td.qz-col-execution-group .qz-badge").Should().ContainSingle()
            .Which.Should().Contain("overflow-wrap: anywhere;");
    }

    /// <summary>
    /// A listing's key is a box no wider than its cell, so the key inside it wraps instead of widening the table: Job
    /// Detail's table of triggers was 1073 px in a 910 px area at 1024 and 1280 once a key kept one line, and Schedule and
    /// State scrolled off sideways. The badge is the cell's child, its link inside it, so the badge's own width holds it.
    /// </summary>
    [Test]
    public void AListingsKeyStaysInsideItsCell()
    {
        Rules(Stylesheet(), ".qz-key-badge").Should().ContainSingle().Which.Should().Contain("max-width: min(100%, 520px);");
    }

    /// <summary>
    /// The run page's values are callers' and jobs' text, which may have no break point: a 200-character requester kept
    /// one line, and at 1440 its cell was 1635 px and the table 1797 px in a 1142 px page, so the content area scrolled
    /// sideways and the status and *View job* left the screen (#4504). Every value cell wraps inside the page instead.
    /// </summary>
    [Test]
    public void ARunsLongValuesWrapInsideTheRunPage()
    {
        Rules(Stylesheet(), ".qz-execution-table td").Should().ContainSingle()
            .Which.Should().Contain("overflow-wrap: anywhere;");
    }

    /// <summary>
    /// A column a grouped listing gives up is collapsed, never <c>display: none</c> (maintainers/dashboard-ui.md): a
    /// group's heading row spans every column, and a cell that spans a column whose cells are taken out keeps that
    /// column in a fixed layout, empty, at the key's expense. Collapsed, it has no width, no padding and nothing drawn
    /// or read, and its cells no text height, so they do not hold a row open.
    /// </summary>
    [Test]
    public void AGroupedListingCollapsesTheColumnsItGivesUp()
    {
        string css = Regex.Replace(Stylesheet(), @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);

        List<string> takenOut = [];
        List<string> collapsed = [];
        foreach (Match rule in Regex.Matches(css, @"([^{}]+)\{([^{}]*)\}"))
        {
            foreach (string selector in rule.Groups[1].Value.Split(',').Select(static part => Regex.Replace(part.Trim(), @"\s+", " ")))
            {
                if (!Regex.IsMatch(selector, @"\.qz-(jobs|triggers)-table(\.[\w-]+)? (th|td)?\.qz-col-[\w-]+$"))
                {
                    continue;
                }

                if (Regex.IsMatch(rule.Groups[2].Value, @"display:\s*none"))
                {
                    takenOut.Add(selector);
                }

                if (Regex.IsMatch(rule.Groups[2].Value, @"visibility:\s*hidden"))
                {
                    collapsed.Add(selector);
                    rule.Groups[2].Value.Should().Contain("width: 0;").And.Contain("padding: 0;").And.Contain("overflow: hidden;",
                        $"{selector} takes no room once it is collapsed");
                }
            }
        }

        takenOut.Should().BeEmpty("a column of a grouped listing is collapsed, not taken out of the table");
        collapsed.Should().Contain(".qz-triggers-table td.qz-col-execution-group").And.Contain(".qz-jobs-table td.qz-col-last-success",
            "both listings give columns up in a narrow window");
        foreach (string cell in collapsed.Where(static selector => selector.Contains(" td.", StringComparison.Ordinal)))
        {
            css.Should().MatchRegex(Regex.Escape(cell) + @"(,[^{}]*)? \{\s*font-size: 0;\s*line-height: 0;",
                $"{cell} has no text height, so it does not hold its row open");
            css.Should().MatchRegex(Regex.Escape(cell) + @" > \*(,[^{}]*)? \{\s*display: none;", $"what {cell} holds is not laid out");
        }
    }

    /// <summary>
    /// A control and a piece of code draw in the browser's own faces unless they are told: Arial in a button and an
    /// input, its default monospace in a code. Each class that names a control sets its font; these two rules are for
    /// the element no class names, and at no specificity, so any class still wins.
    /// </summary>
    [Test]
    public void AControlAndACodeNeverDrawInTheBrowsersOwnFace()
    {
        string css = Stylesheet();

        css.Should().MatchRegex(@"(?m)^:where\(\.qz-dashboard\) :where\(button, input, select, textarea\) \{\s*font-family: inherit;\s*\}");
        css.Should().MatchRegex(@"(?m)^:where\(\.qz-dashboard\) :where\(code, kbd, samp, pre\) \{\s*font-family: var\(--qz-font-mono\);\s*\}");
    }

    /// <summary>
    /// A detail page's main content lays its blocks out as the page lays out its own children, with the same gap and
    /// the same headings, so gathering them in one element moved nothing; and a trigger's upcoming fires stand beside
    /// its properties only where the window has room for both.
    /// </summary>
    [Test]
    public void ADetailPagesMainContentIsLaidOutAsThePageIs()
    {
        string css = Stylesheet();

        string page = Rules(css, ".qz-page").Should().ContainSingle().Subject;
        string body = Rules(css, ".qz-detail-body").Should().ContainSingle().Subject;
        body.Should().Contain("display: flex;").And.Contain("flex-direction: column;").And.Contain("gap: var(--qz-space-md);");
        page.Should().Contain("gap: var(--qz-space-md);", "the gap the body repeats");
        css.Should().MatchRegex(@"\.qz-page > h2,\s*\.qz-detail-body > h2,\s*\.qz-detail-aside > h2 \{", "a heading reads the same in the body as on the page");
        Rules(css, ".qz-detail-columns").Should().ContainSingle().Which.Should().Contain("grid-template-columns: minmax(0, 1fr);", "stacked until there is room");
        css.Should().MatchRegex(@"@media \(min-width: 1280px\) \{\s*\.qz-detail-columns \{\s*grid-template-columns: minmax\(0, 1fr\) minmax\(18rem, 22rem\);");
    }

    /// <summary>One rule for each selector the detail pages' summary uses, and never two blank lines in a row.</summary>
    [Test]
    public void TheStylesheetSaysEachThingOnce()
    {
        string css = Stylesheet().Replace("\r\n", "\n", StringComparison.Ordinal);

        Rules(css, ".qz-detail-meta").Should().ContainSingle();
        css.Should().NotContain("\n\n\n");
    }

    private static string TimelineSection(string css)
    {
        int start = css.IndexOf("27. Timeline", StringComparison.Ordinal);
        int end = css.IndexOf("28. Calendars", StringComparison.Ordinal);
        start.Should().BePositive();
        end.Should().BeGreaterThan(start);
        return css[start..end];
    }

    private static string Stylesheet() => File.ReadAllText(HistoryPageTest.DashboardStylesheet());

    /// <summary>
    /// An empty state's words wrap inside its card, a key with no space in it as well: a missing job's page names the
    /// key, and at 768 px a long one ran out of the card on both sides.
    /// </summary>
    [TestCase(".qz-empty-state-title")]
    [TestCase(".qz-empty-state-text")]
    public void AnEmptyStatesWordsWrapInsideItsCard(string selector)
    {
        Rules(Stylesheet(), selector).Should().ContainSingle().Which.Should().Contain("overflow-wrap: anywhere;");
    }

    private static List<string> Rules(string css, string selector)
    {
        return Regex.Matches(css, "(?m)^" + Regex.Escape(selector) + @" \{([^}]*)\}")
            .Select(static match => match.Groups[1].Value)
            .ToList();
    }

    private static string Token(string body, string name)
    {
        Match token = Regex.Match(body, Regex.Escape(name) + @":\s*(#[0-9a-fA-F]{6})\s*;");
        token.Success.Should().BeTrue($"the theme sets {name} as a six-digit colour");
        return token.Groups[1].Value;
    }

    /// <summary>
    /// Colour distance as the dataviz skill's validator measures it: OKLab ×100, optionally after simulating a colour-vision
    /// deficiency with Machado, Oliveira and Fernandes (2009) at severity 1.0 in linear RGB, the model its thresholds are
    /// calibrated to.
    /// </summary>
    private static class ColourVision
    {
        public static readonly double[][] Protan =
        [
            [0.152286, 1.052583, -0.204868],
            [0.114503, 0.786281, 0.099216],
            [-0.003882, -0.048116, 1.051998]
        ];

        public static readonly double[][] Deutan =
        [
            [0.367322, 0.860646, -0.227968],
            [0.280085, 0.672501, 0.047413],
            [-0.011820, 0.042940, 0.968881]
        ];

        public static double DeltaE(string first, string second, double[][]? deficiency)
        {
            double[] a = OkLab(Simulate(Linear(first), deficiency));
            double[] b = OkLab(Simulate(Linear(second), deficiency));
            return 100 * Math.Sqrt(Math.Pow(a[0] - b[0], 2) + Math.Pow(a[1] - b[1], 2) + Math.Pow(a[2] - b[2], 2));
        }

        private static double[] Linear(string hex)
        {
            return [Channel(1), Channel(3), Channel(5)];

            double Channel(int offset)
            {
                double value = Convert.ToInt32(hex.Substring(offset, 2), 16) / 255.0;
                return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
            }
        }

        private static double[] Simulate(double[] rgb, double[][]? deficiency)
        {
            if (deficiency is null)
            {
                return rgb;
            }

            return [.. deficiency.Select(row => Math.Clamp(row[0] * rgb[0] + row[1] * rgb[1] + row[2] * rgb[2], 0, 1))];
        }

        private static double[] OkLab(double[] rgb)
        {
            double l = Math.Cbrt(0.4122214708 * rgb[0] + 0.5363325363 * rgb[1] + 0.0514459929 * rgb[2]);
            double m = Math.Cbrt(0.2119034982 * rgb[0] + 0.6806995451 * rgb[1] + 0.1073969566 * rgb[2]);
            double s = Math.Cbrt(0.0883024619 * rgb[0] + 0.2817188376 * rgb[1] + 0.6299787005 * rgb[2]);
            return
            [
                0.2104542553 * l + 0.7936177850 * m - 0.0040720468 * s,
                1.9779984951 * l - 2.4285922050 * m + 0.4505937099 * s,
                0.0259040371 * l + 0.7827717662 * m - 0.8086757660 * s
            ];
        }
    }

    /// <summary>CSS's <c>color-mix(in srgb, first share, second)</c>: each encoded channel weighted, rounded to a byte.</summary>
    private static string Mix(string first, double share, string second)
    {
        return "#" + Channel(1) + Channel(3) + Channel(5);

        string Channel(int offset)
        {
            double value = Convert.ToInt32(first.Substring(offset, 2), 16) * share + Convert.ToInt32(second.Substring(offset, 2), 16) * (1 - share);
            return ((int) Math.Round(value)).ToString("x2", System.Globalization.CultureInfo.InvariantCulture);
        }
    }

    private static double Contrast(string foreground, string background)
    {
        double lighter = Math.Max(Luminance(foreground), Luminance(background));
        double darker = Math.Min(Luminance(foreground), Luminance(background));
        return (lighter + 0.05) / (darker + 0.05);

        static double Luminance(string hex)
        {
            double Channel(int offset)
            {
                double value = Convert.ToInt32(hex.Substring(offset, 2), 16) / 255.0;
                return value <= 0.03928 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
            }

            return 0.2126 * Channel(1) + 0.7152 * Channel(3) + 0.0722 * Channel(5);
        }
    }
}
