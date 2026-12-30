using AngleSharp.Dom;

using Bunit;

using Microsoft.AspNetCore.Components;

namespace Quartz.Tests.AspNetCore.Dashboard.Components;

/// <summary>
/// Readers for the markup shapes the dashboard's shared components render, so a test says what it is
/// about rather than repeating a CSS selector.
/// </summary>
internal static class DashboardMarkup
{
    /// <summary>
    /// Types into the box a selector finds, for a test that types more than once. A bound box is given a new handler
    /// each time it is drawn, and bunit drops the old one at once, where a browser's event for it is passed on. An
    /// earlier key's work that ends between looking the box up and typing would draw it again, so both happen in one
    /// step of the renderer.
    /// </summary>
    public static void TypeInto<TComponent>(this IRenderedComponent<TComponent> component, string selector, string text)
        where TComponent : IComponent
    {
        component.InvokeAsync(() => component.Find(selector).Input(text)).GetAwaiter().GetResult();
    }

    /// <summary>
    /// The value shown on the <c>StatCard</c> with the given title.
    /// </summary>
    public static string StatCardValue<TComponent>(this IRenderedComponent<TComponent> component, string title)
        where TComponent : IComponent
    {
        return StatCard(component, title).QuerySelector(".qz-stat-card-value")?.TextContent.Trim() ?? string.Empty;
    }

    /// <summary>
    /// The controls drawn inside a link. A page draws none: a button, a field or a link inside an <c>a</c> is invalid
    /// HTML, and a screen reader reads its name as part of the link's.
    /// </summary>
    public static IReadOnlyList<IElement> ControlsInsideLinks<TComponent>(this IRenderedComponent<TComponent> component)
        where TComponent : IComponent
    {
        return component.FindAll("a button, a input, a select, a textarea, a a");
    }

    /// <summary>
    /// The page's main content (maintainers/dashboard-ui.md), which a settled page has exactly one of: the content, or
    /// the empty state, the error or the refusal that stands in for it.
    /// </summary>
    public static IElement MainContent<TComponent>(this IRenderedComponent<TComponent> component)
        where TComponent : IComponent
    {
        return component.FindAll("[data-qz-main]").Should().ContainSingle("a settled page has exactly one main content").Subject;
    }

    /// <summary>
    /// The value of the figure with the given label in a listing's line of figures, as the History page's
    /// <c>126 runs · 20.6 % succeeded</c>: labelled rather than positional, since the line's figures differ with what
    /// the source can count.
    /// </summary>
    public static string Figure<TComponent>(this IRenderedComponent<TComponent> component, string label)
        where TComponent : IComponent
    {
        IElement? figure = component.FindAll(".qz-figure").FirstOrDefault(element => string.Equals(element.GetAttribute("data-figure"), label, StringComparison.Ordinal));
        return figure?.QuerySelector("strong")?.TextContent.Trim()
               ?? throw new InvalidOperationException($"The page rendered no figure labelled '{label}'.");
    }

    /// <summary>
    /// The <c>href</c> of the link wrapping the <c>StatCard</c> with the given title, or
    /// <see langword="null" /> when that tile is not a link. Titled rather than positional, because
    /// several tiles are links and a bare selector would silently read whichever came first.
    /// </summary>
    public static string? StatCardLinkHref<TComponent>(this IRenderedComponent<TComponent> component, string title)
        where TComponent : IComponent
    {
        return StatCard(component, title).Closest(".qz-stat-card-link")?.GetAttribute("href");
    }

    /// <summary>
    /// The classes on the <c>StatCard</c> with the given title, which carry its colour.
    /// </summary>
    public static ITokenList StatCardClasses<TComponent>(this IRenderedComponent<TComponent> component, string title)
        where TComponent : IComponent
    {
        return StatCard(component, title).ClassList;
    }

    private static IElement StatCard<TComponent>(IRenderedComponent<TComponent> component, string title)
        where TComponent : IComponent
    {
        foreach (IElement card in component.FindAll(".qz-stat-card"))
        {
            if (string.Equals(card.QuerySelector(".qz-stat-card-title")?.TextContent.Trim(), title, StringComparison.Ordinal))
            {
                return card;
            }
        }

        throw new InvalidOperationException($"The page rendered no stat card titled '{title}'.");
    }

    /// <summary>
    /// The CSS modifier the one status→class mapping in the dashboard produced, for example
    /// <c>qz-state-running</c>.
    /// </summary>
    public static string SchedulerStatusModifier<TComponent>(this IRenderedComponent<TComponent> component)
        where TComponent : IComponent
    {
        IElement dot = component.Find(".qz-state-indicator .qz-state-dot");
        foreach (string token in dot.ClassList)
        {
            if (token is not "qz-state-dot" and not "qz-state-dot-lg")
            {
                return token;
            }
        }

        throw new InvalidOperationException("The status dot carried no status modifier class.");
    }

    /// <summary>
    /// The text of every element matching <paramref name="selector" />, trimmed.
    /// </summary>
    public static List<string> TextOfAll<TComponent>(this IRenderedComponent<TComponent> component, string selector)
        where TComponent : IComponent
    {
        List<string> texts = [];
        foreach (IElement element in component.FindAll(selector))
        {
            texts.Add(element.TextContent.Trim());
        }

        return texts;
    }

    /// <summary>
    /// Answers the pause prompt a pause button opened: types <paramref name="reason" /> when there is one,
    /// and confirms.
    /// </summary>
    /// <remarks>
    /// Waited for, because the prompt renders on the click that opened it and a read straight after a
    /// click races the render.
    /// </remarks>
    public static void ConfirmPause<TComponent>(this IRenderedComponent<TComponent> component, string? reason = null)
        where TComponent : IComponent
    {
        component.WaitForElement(".qz-pause-dialog");

        if (reason is not null)
        {
            component.Find("#qz-pause-reason").Change(reason);
        }

        component.Find(".qz-pause-dialog .qz-pause-confirm").Click();
    }

    /// <summary>
    /// Whether the page renders a button with the given label.
    /// </summary>
    public static bool HasButton<TComponent>(this IRenderedComponent<TComponent> component, string label)
        where TComponent : IComponent
    {
        foreach (IElement button in component.FindAll("button"))
        {
            if (string.Equals(button.TextContent.Trim(), label, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The id an element's <c>@ref</c> is focused by, read off its first render: a later render of the element does not
    /// carry it again.
    /// </summary>
    public static string ReferenceOf(this IElement element)
    {
        string? id = element.GetAttribute("blazor:elementreference");
        id.Should().NotBeNullOrEmpty();
        return id!;
    }
}
