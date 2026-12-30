using Bunit;

using FakeItEasy;

using Microsoft.JSInterop;

using Quartz.Dashboard.Components.Layout;
using Quartz.Dashboard.Services;
using Quartz.Tests.AspNetCore.Support;

namespace Quartz.Tests.AspNetCore.Dashboard.Components;

/// <summary>
/// The theme, the time zone and the sidebar a page is painted with: from the request's cookies while it prerenders,
/// from what the prerender handed on when the circuit takes over, and from the browser's storage after that.
/// </summary>
/// <remarks>
/// A page painted with anything else switches in front of the reader: a dark page turns light, the rail folds, every
/// time is written again in another zone.
/// </remarks>
public class DisplayPreferencesTest
{
    /// <summary>An installed zone that is neither the machine's nor UTC, so choosing it is visible.</summary>
    private static readonly string anotherZoneId = TimeZoneInfo.GetSystemTimeZones()
        .First(zone => !string.Equals(zone.Id, TimeZoneInfo.Local.Id, StringComparison.Ordinal)
            && !string.Equals(zone.Id, TimeZoneInfo.Utc.Id, StringComparison.Ordinal))
        .Id;

    [Test]
    public void APageIsPaintedWithThePreferencesTheRequestsCookiesCarry()
    {
        using DashboardComponentContext context = new(requestCookies:
            "qz_theme=light; qz_tz=" + Uri.EscapeDataString(anotherZoneId) + "; qz_sidebar_collapsed=1");
        context.WithScheduler();

        IRenderedComponent<DashboardLayout> layout = RenderLayout(context);

        layout.Find(".qz-dashboard").GetAttribute("data-theme").Should().Be("light",
            "the page arrives painted with the stored theme rather than switching to it once the browser is asked");
        layout.Find(".qz-layout").ClassList.Should().Contain("qz-sidebar-collapsed", "and with the stored rail");
        layout.Find(".qz-sidebar-toggle").GetAttribute("aria-expanded").Should().Be("false");
        context.SchedulerState.SelectedTimeZoneId.Should().Be(anotherZoneId, "and its times in the stored zone");
    }

    [Test]
    public void WithoutTheCookiesAPageIsPaintedWithTheDefaults()
    {
        using DashboardComponentContext context = new(requestCookies: "unrelated=1");
        context.WithScheduler();

        IRenderedComponent<DashboardLayout> layout = RenderLayout(context);

        layout.Find(".qz-dashboard").GetAttribute("data-theme").Should().Be("system");
        layout.Find(".qz-layout").ClassList.Should().NotContain("qz-sidebar-collapsed");
        context.SchedulerState.SelectedTimeZoneId.Should().Be(TimeZoneInfo.Local.Id);
    }

    [TestCase("qz_theme=purple; qz_tz=Mars%2FOlympus_Mons; qz_sidebar_collapsed=maybe")]
    [TestCase("qz_theme=; qz_tz=%20; qz_sidebar_collapsed=")]
    [TestCase("qz_theme=light%3Bdark; qz_tz=UTC%2B99; qz_sidebar_collapsed=11")]
    public void ACookieThatSaysNothingThisDashboardWroteIsIgnored(string cookies)
    {
        using DashboardComponentContext context = new(requestCookies: cookies);
        context.WithScheduler();

        IRenderedComponent<DashboardLayout> layout = RenderLayout(context);

        layout.Find(".qz-dashboard").GetAttribute("data-theme").Should().Be("system",
            "a theme outside the three is not one, whatever the browser sent");
        layout.Find(".qz-layout").ClassList.Should().NotContain("qz-sidebar-collapsed");
        context.SchedulerState.SelectedTimeZoneId.Should().Be(TimeZoneInfo.Local.Id,
            "a zone this machine does not know falls back to its own");
    }

    [TestCase("1", true)]
    [TestCase("true", true)]
    [TestCase("TRUE", true)]
    [TestCase("0", false)]
    [TestCase("false", false)]
    [TestCase("", null)]
    [TestCase(null, null)]
    [TestCase("yes", null)]
    [TestCase("10", null)]
    public void OnlyAFlagThisDashboardWritesSaysWhetherTheRailIsFolded(string? value, bool? expected)
    {
        SchedulerState.ParseFlag(value).Should().Be(expected);
    }

    [Test]
    public void ThePrerenderHandsOnThePreferencesItPaintedWith()
    {
        using DashboardComponentContext context = new(requestCookies:
            "qz_theme=dark; qz_tz=" + Uri.EscapeDataString(anotherZoneId) + "; qz_sidebar_collapsed=1");
        context.WithScheduler();
        RenderLayout(context);

        context.PersistentState.TriggerOnPersisting();

        context.PersistentState.TryTake(DashboardLayout.DisplayPreferencesStateKey, out DisplayPreferences? handedOn)
            .Should().BeTrue("the circuit renders the page again, and must start from what the browser already shows");
        handedOn.Should().Be(new DisplayPreferences("dark", anotherZoneId, SidebarCollapsed: true));
    }

    [Test]
    public void TheCircuitStartsFromThePreferencesThePrerenderHandedOn()
    {
        // No cookie reaches this render, as none reaches a circuit whose connection carries no request to rely on.
        using DashboardComponentContext context = new();
        context.WithScheduler();
        context.PersistentState.Persist(DashboardLayout.DisplayPreferencesStateKey,
            new DisplayPreferences("dark", anotherZoneId, SidebarCollapsed: true));

        IRenderedComponent<DashboardLayout> layout = RenderLayout(context);

        layout.Find(".qz-dashboard").GetAttribute("data-theme").Should().Be("dark",
            "the circuit's first render is the page the prerender painted, so nothing switches as it takes over");
        layout.Find(".qz-layout").ClassList.Should().Contain("qz-sidebar-collapsed");
        context.SchedulerState.SelectedTimeZoneId.Should().Be(anotherZoneId);
    }

    [Test]
    public void APreferenceHandedOnIsCheckedAsACookieWouldBe()
    {
        using DashboardComponentContext context = new();
        context.WithScheduler();
        context.PersistentState.Persist(DashboardLayout.DisplayPreferencesStateKey,
            new DisplayPreferences("purple", "Mars/Olympus_Mons", SidebarCollapsed: false));

        IRenderedComponent<DashboardLayout> layout = RenderLayout(context);

        layout.Find(".qz-dashboard").GetAttribute("data-theme").Should().Be("system");
        context.SchedulerState.SelectedTimeZoneId.Should().Be(TimeZoneInfo.Local.Id);
    }

    [Test]
    public void PreferencesTheBrowserStoredOverThePaintedOnesApplyInOneHeldFrameAndAreWrittenBack()
    {
        // The page was painted with the defaults, because its cookies had gone; local storage still has the choice.
        using DashboardComponentContext context = new(requestCookies: "unrelated=1");
        context.WithScheduler();
        context.JSInterop.Setup<string?>("quartzDashboardPrefs.get", "qz_theme").SetResult("light");
        context.JSInterop.Setup<string?>("quartzDashboardPrefs.get", "qz_tz").SetResult(anotherZoneId);
        context.JSInterop.Setup<string?>("quartzDashboardPrefs.get", "qz_sidebar_collapsed").SetResult("1");

        IRenderedComponent<DashboardLayout> layout = RenderLayout(context);

        layout.WaitForAssertion(() =>
        {
            layout.Find(".qz-dashboard").GetAttribute("data-theme").Should().Be("light");
            layout.Find(".qz-layout").ClassList.Should().Contain("qz-sidebar-collapsed");
            context.SchedulerState.SelectedTimeZoneId.Should().Be(anotherZoneId);
            Writes(context).Should().BeEquivalentTo(
                [("qz_theme", "light"), ("qz_tz", anotherZoneId), ("qz_sidebar_collapsed", "1")],
                "a cookie that disagrees with the stored choice is written again, so the next page load is painted with it");
        });
        layout.Find(".qz-dashboard").ClassList.Should().Contain("qz-settling",
            "the frame that switches holds the transitions, so the theme and the rail do not animate into place");
        context.JSInterop.VerifyInvoke("quartzDashboardDom.releaseTransitions")
            .Arguments.Should().ContainSingle("the transitions go again once that frame is in the browser");
    }

    [Test]
    public void TheTransitionsGoAgainWhenTheScriptCannotReleaseThem()
    {
        using DashboardComponentContext context = new(requestCookies: "unrelated=1");
        context.WithScheduler();
        context.JSInterop.Setup<string?>("quartzDashboardPrefs.get", "qz_theme").SetResult("dark");
        context.JSInterop.SetupVoid("quartzDashboardDom.releaseTransitions", _ => true)
            .SetException(new JSException("the element is gone"));

        IRenderedComponent<DashboardLayout> layout = RenderLayout(context);

        layout.WaitForAssertion(() =>
        {
            layout.Find(".qz-dashboard").GetAttribute("data-theme").Should().Be("dark");
            layout.Find(".qz-dashboard").ClassList.Should().NotContain("qz-settling",
                "a hold the script could not release is taken off by a render, or nothing would animate again until the next navigation");
        });
    }

    [Test]
    public void ThePrerenderHandsOnTheSchedulerItShowed()
    {
        using DashboardComponentContext context = new(rememberedScheduler: "w1/QuartzScheduler");
        GivenTwoSchedulers(context);
        IRenderedComponent<DashboardLayout> layout = RenderLayout(context);
        layout.WaitForAssertion(() => context.SchedulerState.ActiveSchedulerName.Should().Be("w1/QuartzScheduler"));

        context.PersistentState.TriggerOnPersisting();

        context.PersistentState.TryTake(DashboardLayout.SchedulerStateKey, out string? handedOn)
            .Should().BeTrue("the circuit lists the schedulers again, and must open on the one the browser already shows");
        handedOn.Should().Be("w1/QuartzScheduler");
    }

    [Test]
    public void TheCircuitOpensOnTheSchedulerThePrerenderHandedOn()
    {
        // No cookie reaches this render, as none reaches a circuit whose connection carries no request to rely on.
        using DashboardComponentContext context = new();
        GivenTwoSchedulers(context);
        context.PersistentState.Persist(DashboardLayout.SchedulerStateKey, "w1/QuartzScheduler");

        RenderLayout(context);

        context.SchedulerState.ActiveSchedulerName.Should().Be("w1/QuartzScheduler",
            "the first scheduler is the default only where nothing was remembered");
    }

    [Test]
    public void ASchedulerHandedOnThatTheListingNoLongerCarriesFallsBack()
    {
        using DashboardComponentContext context = new();
        GivenTwoSchedulers(context);
        context.PersistentState.Persist(DashboardLayout.SchedulerStateKey, "gone/QuartzScheduler");

        RenderLayout(context);

        context.SchedulerState.ActiveSchedulerName.Should().Be("core",
            "what the prerender handed on is a remembered key, and the listing still decides whether it may be opened");
    }

    [Test]
    public void PreferencesTheBrowserStoredThatMatchThePaintedOnesChangeNothing()
    {
        using DashboardComponentContext context = new(requestCookies:
            "qz_theme=light; qz_tz=" + Uri.EscapeDataString(anotherZoneId) + "; qz_sidebar_collapsed=1");
        context.WithScheduler();
        context.JSInterop.Setup<string?>("quartzDashboardPrefs.get", "qz_theme").SetResult("light");
        context.JSInterop.Setup<string?>("quartzDashboardPrefs.get", "qz_tz").SetResult(anotherZoneId);
        context.JSInterop.Setup<string?>("quartzDashboardPrefs.get", "qz_sidebar_collapsed").SetResult("1");

        IRenderedComponent<DashboardLayout> layout = RenderLayout(context);

        layout.WaitForAssertion(() => context.JSInterop.Invocations
            .Count(invocation => invocation.Identifier == "quartzDashboardPrefs.get").Should().Be(5, "the theme, the zone, the rail, and History's chart and ranking of jobs"));
        Writes(context).Should().BeEmpty("the cookies already say what local storage does");
        layout.Find(".qz-dashboard").ClassList.Should().NotContain("qz-settling");
        context.JSInterop.Invocations.Should().NotContain(invocation => invocation.Identifier == "quartzDashboardDom.releaseTransitions");
    }

    /// <summary>A scheduler in this process, which is the default, and one behind the target <c>w1</c>.</summary>
    private static void GivenTwoSchedulers(DashboardComponentContext context)
    {
        SchedulerHeaderDto core = TestData.Dashboard.SchedulerHeader("core");
        SchedulerHeaderDto remote = TestData.Dashboard.SchedulerHeader("QuartzScheduler", origin: SchedulerOrigin.Remote, target: "w1");
        foreach (SchedulerHeaderDto scheduler in new[] { core, remote })
        {
            A.CallTo(() => context.Api.GetScheduler(scheduler.Key, A<CancellationToken>._))
                .Returns(TestData.Dashboard.SchedulerDetail(SchedulerStatus.Running, scheduler.SchedulerName));
        }

        A.CallTo(() => context.Api.GetSchedulers(A<CancellationToken>._)).Returns(new List<SchedulerHeaderDto> { core, remote });
    }

    private static IRenderedComponent<DashboardLayout> RenderLayout(DashboardComponentContext context)
    {
        return context.Render<DashboardLayout>(parameters => parameters
            .Add(x => x.Body, builder => builder.AddMarkupContent(0, "<p>the page</p>")));
    }

    /// <summary>The preferences written to the browser, each as its key and value.</summary>
    private static List<(string? Key, string? Value)> Writes(DashboardComponentContext context)
    {
        return context.JSInterop.Invocations
            .Where(invocation => invocation.Identifier == "quartzDashboardPrefs.set")
            .Select(invocation => (invocation.Arguments[0] as string, invocation.Arguments[1] as string))
            .ToList();
    }
}
