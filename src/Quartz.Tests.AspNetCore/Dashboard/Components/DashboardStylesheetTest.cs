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
    /// <summary>Every colour a page sets text in, which each background it sits on has to carry at 4.5:1.</summary>
    private static readonly string[] TextTokens =
    [
        "--qz-color-text", "--qz-color-text-secondary", "--qz-color-text-muted", "--qz-color-link", "--qz-color-primary-text",
        "--qz-color-success", "--qz-color-warning", "--qz-color-danger", "--qz-color-info", "--qz-color-executing",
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
    /// field's edge and the focus ring at 3:1 against what they sit on.
    /// </summary>
    [Test]
    public void ThemeTokensPassAA()
    {
        string css = Stylesheet();

        List<string> themes = [];
        foreach (Match block in Regex.Matches(css, @"([^{}]+)\{([^{}]*)\}"))
        {
            string body = block.Groups[2].Value;
            // A block that declares the colours, not a rule that uses them.
            if (!body.Contains("--qz-color-text:", StringComparison.Ordinal))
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
        }

        themes.Should().HaveCount(4, "light, dark by preference, and the two explicit theme choices each set the colours");
        css.Should().Contain("color: var(--qz-via-api-text);").And.Contain("color: var(--qz-via-mcp-text);",
            "the Action Log's Via badges take the text colours checked above");
        Rules(css, ".qz-run-badge").Should().ContainSingle().Which.Should()
            .Contain("background-color: var(--qz-color-info-bg);").And.Contain("color: var(--qz-color-info);",
                "History's run badges are 12 px text on the info tint, the pair checked above; on the old tokens they were 4.24:1 in light and 3.13:1 in dark");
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
    /// while a dashboard page is its child, else the window scrolls 16 px past the dashboard that fills it. At no
    /// specificity, so a host's own rule for its body wins.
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

        outside.Should().Equal([":where(body:has(> .qz-dashboard)) {margin: 0;}"],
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
    [TestCase(".qz-dashboard", "overflow: hidden;")]
    public void TheDashboardContainsWhatItPositions(string selector, string overflow)
    {
        Rules(Stylesheet(), selector).Should().Contain(body => body.Contains(overflow, StringComparison.Ordinal)
                && body.Contains("position: relative;", StringComparison.Ordinal),
            $"{selector} clips or scrolls what is inside it, so it is the containing block of what it holds too");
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

    private static string Stylesheet() => File.ReadAllText(HistoryPageTest.DashboardStylesheet());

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
