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
/// What the stylesheet promises every page: readable colours in every theme, a focus ring a keyboard user can follow,
/// and stillness for a reader who asks for it.
/// </summary>
public class DashboardStylesheetTest
{
    /// <summary>Every colour a page sets text in, which each background it sits on has to carry at 4.5:1.</summary>
    private static readonly string[] TextTokens =
    [
        "--qz-color-text", "--qz-color-text-secondary", "--qz-color-text-muted", "--qz-color-primary-text",
        "--qz-color-success", "--qz-color-warning", "--qz-color-danger", "--qz-color-info"
    ];

    /// <summary>The page, a card, a table's head, a hovered row or link, and a keyboard-focused row.</summary>
    private static readonly string[] Backgrounds =
    [
        "--qz-color-surface", "--qz-color-bg", "--qz-color-surface-alt", "--qz-color-surface-hover", "--qz-color-primary-soft"
    ];

    /// <summary>Text on a fill or on its own tint: buttons, the tooltip, the active navigation item, alerts and tags.</summary>
    private static readonly (string Text, string Background, string Where)[] FillPairs =
    [
        ("--qz-color-text-inverse", "--qz-color-primary", "a primary button"),
        ("--qz-color-text-inverse", "--qz-color-primary-hover", "a hovered primary button"),
        ("--qz-color-text-inverse", "--qz-color-danger", "a danger button"),
        ("--qz-color-text-inverse", "--qz-color-danger-hover", "a hovered danger button"),
        ("--qz-color-text-inverse", "--qz-color-text", "a tooltip"),
        ("--qz-color-primary-text", "--qz-color-primary-light", "the active navigation item, a group badge and the calendar tag"),
        ("--qz-color-success", "--qz-color-success-bg", "a success alert and the simple tag"),
        ("--qz-color-warning", "--qz-color-warning-bg", "a warning alert and the daily tag"),
        ("--qz-color-danger", "--qz-color-danger-bg", "an error alert"),
        ("--qz-color-info", "--qz-color-info-bg", "an info alert and the cron tag")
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
            // A block that declares the colours, not a rule that uses them.
            if (!body.Contains("--qz-color-text:", StringComparison.Ordinal))
            {
                continue;
            }

            string theme = Regex.Replace(block.Groups[1].Value, @"/\*.*?\*/", string.Empty, RegexOptions.Singleline).Trim();
            // The dark-by-preference block is a :root inside a media query: name the query, or its failure reads as light's.
            Match media = Regex.Match(css[..block.Index], @"(@media[^{}]*)\{$");
            if (media.Success)
            {
                theme = media.Groups[1].Value.Trim() + " " + theme;
            }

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

            foreach (string background in Backgrounds)
            {
                Contrast(Token(body, "--qz-color-border-control"), Token(body, background)).Should().BeGreaterThanOrEqualTo(3,
                    $"a field's edge is what shows where to type, on {background} in {theme}: Job Detail's data-map fields sit in rows that hover");
            }

            foreach (string background in Backgrounds.Concat(["--qz-color-primary-light"]))
            {
                Contrast(Token(body, "--qz-color-focus"), Token(body, background)).Should().BeGreaterThanOrEqualTo(3,
                    $"the focus ring shows where focus is, on {background} in {theme}: a surface, or the active item's tint");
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

        Rules(css, ".qz-brand-mark-hand").Should().ContainSingle().Which.Should().Contain("color: var(--qz-color-brand);",
            "the mark's hand and ticks take the brand green checked above");
    }

    /// <summary>
    /// Blue text is <c>--qz-color-primary-text</c>. <c>--qz-color-primary</c> is the blue of fills and edges, 2.8:1 on a
    /// hovered row in dark, so a rule that set text in it would pass <see cref="ThemeTokensPassAA" /> and still fail AA
    /// on the page.
    /// </summary>
    [Test]
    public void BlueTextIsPrimaryText()
    {
        string css = Regex.Replace(Stylesheet(), @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);

        Regex.Matches(css, @"(?<![-\w])color:\s*var\(--qz-color-primary\)").Should().BeEmpty(
            "text in blue takes --qz-color-primary-text, which reads at 4.5:1 or more on every background");
    }

    /// <summary>
    /// A text field and a select show where focus is with the same 2 px ring as every other control. They drew only a
    /// pale halo, 1.2:1 on the surface, with the browser's own outline switched off.
    /// </summary>
    [TestCase(".qz-input:focus")]
    [TestCase(".qz-select:focus")]
    [TestCase(".qz-scheduler-select:focus")]
    public void AFieldDrawsTheFocusRing(string selector)
    {
        Rules(Stylesheet(), selector).Should().ContainSingle().Which.Should()
            .Contain("outline: 2px solid var(--qz-color-focus);", $"{selector} is where a keyboard user is")
            .And.Contain("box-shadow: none;", "the halo is gone, not drawn beside the ring");
    }

    /// <summary>
    /// A link and a checkbox draw the dashboard's ring, not the browser's: View details, a calendar's name, the
    /// Calendars and Live Logs checkboxes. At no specificity for a link, so a link's own ring wins.
    /// </summary>
    [TestCase(":where(.qz-dashboard) :where(a:focus-visible)")]
    [TestCase(":where(.qz-dashboard) input[type=\"checkbox\"]:focus-visible")]
    public void ALinkAndACheckboxDrawTheFocusRing(string selector)
    {
        Rules(Stylesheet(), selector).Should().ContainSingle().Which.Should()
            .Contain("outline: 2px solid var(--qz-color-focus);", $"{selector} is where a keyboard user is");
    }

    /// <summary>
    /// Every focus ring is <c>--qz-color-focus</c>, which carries 3:1 on every surface. In dark the primary blue was
    /// 2.8:1 on a hovered row or link.
    /// </summary>
    [Test]
    public void EveryFocusRingIsTheFocusColour()
    {
        string css = Regex.Replace(Stylesheet(), @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);

        List<string> rings = Regex.Matches(css, @"(?<![-\w])outline:\s*[^;]*var\((--qz-[a-z-]+)\)")
            .Select(static ring => ring.Groups[1].Value)
            .ToList();

        rings.Should().NotBeEmpty().And.OnlyContain(ring => ring == "--qz-color-focus",
            "a ring drawn in another colour is not checked at 3:1 on every surface");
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
    /// The stylesheet styles nothing outside the dashboard but one rule: the host's body loses the browser's 8 px margin
    /// while a dashboard page is its child, else the dashboard sits in an 8 px frame and a page no taller than the window
    /// still scrolls 16 px. At no specificity, so a host's own rule for its body wins. The theme blocks on
    /// <c>:root</c> declare the dashboard's own custom properties only, and style nothing.
    /// </summary>
    [Test]
    public void TheOnlyRuleOutsideTheDashboardZeroesTheBodyMarginUnderIt()
    {
        string css = Regex.Replace(Stylesheet(), @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);

        List<string> outside = Regex.Matches(css, @"([^{}]+)\{([^{}]*)\}")
            .Select(static rule => (Selector: Regex.Replace(rule.Groups[1].Value.Trim(), @"\s+", " "), Body: rule.Groups[2].Value))
            .Where(static rule => Regex.IsMatch(rule.Selector, @"(^|[\s,>(])(html|body|:root)\b"))
            .Where(static rule => !string.IsNullOrWhiteSpace(Regex.Replace(rule.Body, @"--qz-[\w-]+\s*:[^;]*;", string.Empty)))
            .Select(static rule => rule.Selector + " {" + Regex.Replace(rule.Body.Trim(), @"\s+", " ") + "}")
            .ToList();

        outside.Should().Equal([":where(body:has(> .qz-dashboard)) {margin: 0;}"],
            "the host's document is the host's, but for the margin around a dashboard that fills the window");
    }

    private static string Stylesheet() => File.ReadAllText(StylesheetPath());

    private static string StylesheetPath()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null)
        {
            string path = Path.Combine(directory.FullName, "src", "Quartz.Dashboard", "wwwroot", "css", "quartz-dashboard.css");
            if (File.Exists(path))
            {
                return path;
            }

            directory = directory.Parent;
        }

        throw new FileNotFoundException("quartz-dashboard.css was not found above " + AppContext.BaseDirectory);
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
