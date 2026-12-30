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

using Quartz.Dashboard.Components.Shared;

namespace Quartz.Tests.AspNetCore.Dashboard.Components;

/// <summary>
/// The button that holds a row's rare actions, and its list. The list is a native popover, so opening it, closing it
/// on Escape or on a click beside it, and giving focus back to the button are the browser's, and need no script of the
/// dashboard's: what is held here is the markup the browser does that from.
/// </summary>
public class MenuButtonTest
{
    private DashboardComponentContext context = null!;

    [SetUp]
    public void SetUp()
    {
        context = new DashboardComponentContext();
    }

    [TearDown]
    public void TearDown()
    {
        context.Dispose();
    }

    [Test]
    public void TheButtonNamesTheListItOpensAndTheListIsPlacedByTheButton()
    {
        IRenderedComponent<MenuButton> menu = RenderMenu(() => { });

        IElement button = menu.Find("button.qz-menu-button");
        IElement list = menu.Find(".qz-menu-popover");
        button.GetAttribute("aria-label").Should().Be("More actions for reports.nightly", "the button shows no words");
        button.GetAttribute("type").Should().Be("button");
        list.GetAttribute("popover").Should().Be("auto", "Escape and a click beside it close it, and focus goes back to the button");
        button.GetAttribute("popovertarget").Should().Be(list.Id, "the browser opens the list the button names");
        string anchor = Regex.Match(button.GetAttribute("style")!, @"anchor-name:\s*(--[\w-]+)").Groups[1].Value;
        anchor.Should().NotBeEmpty();
        list.GetAttribute("style").Should().Contain("position-anchor: " + anchor, "the stylesheet places the list by its own button");
    }

    /// <summary>A button without words of its own is the three dots, named by its label.</summary>
    [Test]
    public void AButtonWithoutTextIsTheEllipsisNamedByItsLabel()
    {
        IRenderedComponent<MenuButton> menu = RenderMenu(() => { });

        IElement button = menu.Find("button.qz-menu-button");
        button.GetAttribute("class").Should().Be("qz-button qz-button-ghost qz-menu-button");
        button.GetAttribute("title").Should().Be("More actions for reports.nightly");
        button.Children.Should().ContainSingle().Which.GetAttribute("data-icon").Should().Be("ellipsis");
        menu.Find(".qz-menu-popover").GetAttribute("class").Should().Be("qz-menu-popover");
    }

    /// <summary>Words name the button, so it has no label and no tooltip of its own, and a chevron says it opens.</summary>
    [Test]
    public void AButtonWithTextShowsItAndAChevronAndIsNamedByIt()
    {
        IRenderedComponent<MenuButton> menu = context.Render<MenuButton>(parameters => parameters
            .Add(x => x.Label, "Common schedules")
            .Add(x => x.Text, "Common schedules"));

        IElement button = menu.Find("button.qz-button");
        button.TextContent.Trim().Should().Be("Common schedules");
        button.HasAttribute("aria-label").Should().BeFalse();
        button.HasAttribute("title").Should().BeFalse();
        button.ClassList.Should().NotContain("qz-menu-button", "that one is as wide as it is tall");
        button.QuerySelector("svg")!.GetAttribute("data-icon").Should().Be("chevron-down");
        button.GetAttribute("popovertarget").Should().Be(menu.Find(".qz-menu-popover").Id);
    }

    [Test]
    public void ChoosingAnItemRunsItAndClosesTheList()
    {
        int paused = 0;
        IRenderedComponent<MenuButton> menu = RenderMenu(() => paused++);

        IElement item = menu.Find("[data-testid=menu-pause]");
        item.Click();

        paused.Should().Be(1);
        item.GetAttribute("popovertarget").Should().Be(menu.Find(".qz-menu-popover").Id);
        item.GetAttribute("popovertargetaction").Should().Be("hide", "the list closes when one of its actions is taken");
        item.TextContent.Trim().Should().Be("Pause");
    }

    /// <summary>
    /// An action that cannot be taken now is still listed, so the list reads the same from row to row: it stays in the
    /// Tab order, says why in its second line, and does nothing.
    /// </summary>
    [Test]
    public void AnItemThatCannotBeTakenStaysInTheTabOrderSaysWhyAndDoesNothing()
    {
        int reset = 0;
        IRenderedComponent<MenuButton> menu = context.Render<MenuButton>(parameters => parameters
            .Add(x => x.Label, "More actions for reports.nightly")
            .AddChildContent<MenuItem>(item => item
                .Add(x => x.TestId, "menu-reset")
                .Add(x => x.Refused, "The trigger is not in the Error state.")
                .Add(x => x.OnClick, () => reset++)
                .AddChildContent("Reset error state")));

        IElement item = menu.Find("[data-testid=menu-reset]");
        Action choose = () => item.Click();

        choose.Should().Throw<MissingEventHandlerException>("nothing listens for a click on it");
        reset.Should().Be(0);
        item.GetAttribute("aria-disabled").Should().Be("true");
        item.HasAttribute("disabled").Should().BeFalse("a disabled button leaves the Tab order, and its reason with it");
        item.HasAttribute("popovertarget").Should().BeFalse("choosing it does nothing, closing the list included");
        item.QuerySelector(".qz-menu-item-text")!.TextContent.Should().Be("Reset error state");
        item.QuerySelector(".qz-menu-item-reason")!.TextContent.Should().Be("The trigger is not in the Error state.");
    }

    [Test]
    public void EachMenuOnAPageHasAListOfItsOwn()
    {
        IRenderedComponent<MenuButton> first = RenderMenu(() => { });
        IRenderedComponent<MenuButton> second = RenderMenu(() => { });

        second.Find(".qz-menu-popover").Id.Should().NotBe(first.Find(".qz-menu-popover").Id);
        second.Find("button.qz-menu-button").GetAttribute("style").Should().NotBe(first.Find("button.qz-menu-button").GetAttribute("style"));
    }

    /// <summary>
    /// The stylesheet shows the list only while it is open and sets its colours: a display set for both states would
    /// keep every row's list on the page, and a popover's own colours are the system's, black on white in the dark theme.
    /// </summary>
    [Test]
    public void TheStylesheetLeavesAClosedListHiddenAndColoursAnOpenOne()
    {
        string css = File.ReadAllText(HistoryPageTest.DashboardStylesheet());

        string list = Regex.Match(css, @"(?m)^\.qz-menu-popover \{([^}]*)\}").Groups[1].Value;
        list.Should().NotContain("display:", "the browser hides a closed popover with a rule of its own");
        list.Should().Contain("color: var(--qz-color-text);").And.Contain("background-color: var(--qz-color-surface);");
        Regex.Match(css, @"(?m)^\.qz-menu-popover:popover-open \{([^}]*)\}").Groups[1].Value.Should().Contain("display: flex;");
        string item = Regex.Match(css, @"(?m)^\.qz-menu-item \{([^}]*)\}").Groups[1].Value;
        item.Should().Contain("color: inherit;").And.Contain("font: inherit;", "a button draws in the system's font and text colour unless it is told");
    }

    private IRenderedComponent<MenuButton> RenderMenu(Action pause)
    {
        return context.Render<MenuButton>(parameters => parameters
            .Add(x => x.Label, "More actions for reports.nightly")
            .AddChildContent<MenuItem>(item => item
                .Add(x => x.TestId, "menu-pause")
                .Add(x => x.OnClick, pause)
                .AddChildContent("Pause")));
    }
}
