
using System.Text.RegularExpressions;

using Microsoft.AspNetCore.Components;

using Quartz.Dashboard.Components;

namespace Quartz.Tests.AspNetCore.Dashboard;

public class DashboardLinkTest
{
    private static QuartzDashboardOptions DefaultOptions => new();

    private static QuartzDashboardOptions CustomPathOptions => new() { DashboardPath = "/my-api/quartz" };

    /// <summary>
    /// The way back to the application is under the application's path base, from either shape of the base URI, and an
    /// absolute address is used as given (#4506).
    /// </summary>
    [TestCase("/admin", null, "https://host/", "/admin")]
    [TestCase("/admin", null, "https://host/app/", "/app/admin")]
    [TestCase("/", null, "https://host/app/", "/app/")]
    // custom path, static SSR shape: the base URI is the path base
    [TestCase("/admin", "/ops/scheduler", "https://host/", "/admin")]
    [TestCase("/admin", "/ops/scheduler", "https://host/app/", "/app/admin")]
    // custom path, interactive circuit shape: the base URI is the dashboard root under the path base
    [TestCase("/admin", "/ops/scheduler", "https://host/ops/scheduler/", "/admin")]
    [TestCase("/admin", "/ops/scheduler", "https://host/app/ops/scheduler/", "/app/admin")]
    [TestCase("https://admin.example/ops", null, "https://host/app/", "https://admin.example/ops")]
    [TestCase(null, null, "https://host/", null)]
    [TestCase("  ", null, "https://host/", null)]
    public void TheWayBackIsUnderTheApplicationsPathBase(string? applicationPath, string? dashboardPath, string baseUri, string? expected)
    {
        QuartzDashboardOptions options = new() { ApplicationPath = applicationPath };
        if (dashboardPath is not null)
        {
            options.DashboardPath = dashboardPath;
        }

        DashboardLink.ToApplication(baseUri, options).Should().Be(expected);
    }

    // default path: the base URI is the application root (or path base); the base-relative
    // path carries the "quartz" prefix
    [TestCase("https://host/quartz", "https://host/", "")]
    [TestCase("https://host/quartz/", "https://host/", "")]
    [TestCase("https://host/quartz/jobs", "https://host/", "jobs")]
    [TestCase("https://host/QUARTZ/JOBS", "https://host/", "JOBS")]
    [TestCase("https://host/quartz/jobs?page=2", "https://host/", "jobs")]
    [TestCase("https://host/quartz/jobs#fragment", "https://host/", "jobs")]
    [TestCase("https://host/app/quartz/jobs", "https://host/app/", "jobs")]
    [TestCase("https://host/other", "https://host/", null)]
    [TestCase("https://host/quartzx", "https://host/", null)]
    [TestCase("https://elsewhere/quartz", "https://host/", null)]
    // the application root itself (with or without the trailing slash) is not a dashboard location
    [TestCase("https://host", "https://host/", null)]
    [TestCase("https://host/app", "https://host/app/", null)]
    // default path with UsePathBase("/quartz"): the dashboard lives at /quartz/quartz, a bare
    // /quartz/jobs is a host application URL and must not resolve as a dashboard location
    [TestCase("https://host/quartz/quartz/jobs", "https://host/quartz/", "jobs")]
    [TestCase("https://host/quartz/jobs", "https://host/quartz/", null)]
    public void ToDashboardRelativePathShouldResolveDefaultPathUris(string uri, string baseUri, string? expected)
    {
        DashboardLink.ToDashboardRelativePath(uri, baseUri, DefaultOptions).Should().Be(expected);
    }

    // custom path, static SSR shape: the base URI is the application root (or path base); the
    // base-relative path carries the full dashboard path prefix
    [TestCase("https://host/my-api/quartz", "https://host/", "")]
    [TestCase("https://host/my-api/quartz/", "https://host/", "")]
    [TestCase("https://host/my-api/quartz/jobs?page=2", "https://host/", "jobs")]
    [TestCase("https://host/my-api/quartz/triggers/g/n", "https://host/", "triggers/g/n")]
    [TestCase("https://host/app/my-api/quartz/jobs", "https://host/app/", "jobs")]
    [TestCase("https://host/quartz/jobs", "https://host/", null)]
    [TestCase("https://host/other", "https://host/", null)]
    // custom path, interactive circuit shape: the base URI is the rendered dashboard-rooted
    // <base href>, so the base-relative path is already dashboard-rooted
    [TestCase("https://host/my-api/quartz/jobs", "https://host/my-api/quartz/", "jobs")]
    [TestCase("https://host/my-api/quartz/jobs/DEFAULT/x", "https://host/my-api/quartz/", "jobs/DEFAULT/x")]
    [TestCase("https://host/my-api/quartz/", "https://host/my-api/quartz/", "")]
    [TestCase("https://host/my-api/quartz", "https://host/my-api/quartz/", "")]
    [TestCase("https://host/my-api/quartz?page=2", "https://host/my-api/quartz/", "")]
    [TestCase("https://host/app/my-api/quartz/jobs", "https://host/app/my-api/quartz/", "jobs")]
    [TestCase("https://host/elsewhere", "https://host/my-api/quartz/", null)]
    public void ToDashboardRelativePathShouldResolveCustomPathUris(string uri, string baseUri, string? expected)
    {
        DashboardLink.ToDashboardRelativePath(uri, baseUri, CustomPathOptions).Should().Be(expected);
    }

    // a custom DashboardPath whose name collides with a dashboard page route must not be
    // prefix-stripped on the interactive circuit, where the base URI is already dashboard-rooted
    [TestCase("https://host/jobs/jobs", "https://host/jobs/", "jobs")]
    [TestCase("https://host/jobs/jobs/DEFAULT/x", "https://host/jobs/", "jobs/DEFAULT/x")]
    [TestCase("https://host/jobs", "https://host/jobs/", "")]
    [TestCase("https://host/jobs/jobs", "https://host/", "jobs")]
    [TestCase("https://host/jobs", "https://host/", "")]
    public void ToDashboardRelativePathShouldResolveRouteNameCollidingCustomPath(string uri, string baseUri, string? expected)
    {
        var options = new QuartzDashboardOptions { DashboardPath = "/jobs" };
        DashboardLink.ToDashboardRelativePath(uri, baseUri, options).Should().Be(expected);
    }

    // browsers emit percent-encoded URIs; the configured path must be compared in encoded form
    [TestCase("https://host/my%20path/jobs", "https://host/", "jobs")]
    [TestCase("https://host/my%20path/jobs", "https://host/my%20path/", "jobs")]
    [TestCase("https://host/my%20path", "https://host/my%20path/", "")]
    public void ToDashboardRelativePathShouldCompareEncodedForms(string uri, string baseUri, string? expected)
    {
        var options = new QuartzDashboardOptions { DashboardPath = "/my path" };
        DashboardLink.ToDashboardRelativePath(uri, baseUri, options).Should().Be(expected);
    }

    // the shape check must compare the base URI's PATH, not the whole absolute URI: a host name
    // whose tail equals the dashboard path (e.g. host "scheduler" with DashboardPath "/scheduler")
    // must not be mistaken for the interactive dashboard-rooted shape
    [TestCase("http://scheduler/scheduler/jobs", "http://scheduler/", "jobs")]
    [TestCase("http://scheduler/scheduler", "http://scheduler/", "")]
    public void ToDashboardRelativePathShouldNotMatchHostNameSuffix(string uri, string baseUri, string? expected)
    {
        var options = new QuartzDashboardOptions { DashboardPath = "/scheduler" };
        DashboardLink.ToDashboardRelativePath(uri, baseUri, options).Should().Be(expected);
    }

    [Test]
    public void LinksShouldBeDashboardRelativeWithCustomPath()
    {
        DashboardLink.To(CustomPathOptions, "").Should().Be("");
        DashboardLink.To(CustomPathOptions, "jobs").Should().Be("jobs");
    }

    [Test]
    public void LinksShouldCarryDashboardRootWithDefaultPath()
    {
        DashboardLink.To(DefaultOptions, "").Should().Be("quartz");
        DashboardLink.To(DefaultOptions, "jobs").Should().Be("quartz/jobs");
    }

    [TestCase("quartz/jobs?page=2", "quartz/jobs")]
    [TestCase("/quartz/jobs/#fragment", "quartz/jobs")]
    [TestCase("quartz/", "quartz")]
    [TestCase("", "")]
    public void NormalizeRelativePathShouldStripQueryFragmentAndSlashes(string input, string expected)
    {
        DashboardLink.NormalizeRelativePath(input).Should().Be(expected);
    }

    /// <summary>
    /// A navigation resolves against the <c>NavigationManager</c>'s base URI, which under a custom path is the
    /// application path base while the page prerenders and the dashboard root on the circuit. The absolute URI is the
    /// same location in both shapes (#4500: the Agenda's prerender redirected to <c>/agenda</c> at the application root).
    /// </summary>
    // default path: the base URI is the application root or path base
    [TestCase(null, "https://host/", "agenda?preset=next-24-hours", "https://host/quartz/agenda?preset=next-24-hours")]
    [TestCase(null, "https://host/app/", "jobs?group=a&name=b", "https://host/app/quartz/jobs?group=a&name=b")]
    [TestCase(null, "https://host/", "", "https://host/quartz")]
    // custom path, prerender shape: the base URI is the application root or path base
    [TestCase("/admin/scheduler", "https://host/", "agenda?preset=next-24-hours", "https://host/admin/scheduler/agenda?preset=next-24-hours")]
    [TestCase("/admin/scheduler", "https://host/app/", "agenda?preset=next-24-hours", "https://host/app/admin/scheduler/agenda?preset=next-24-hours")]
    // custom path, interactive shape: the base URI is the dashboard root, in the request's casing
    [TestCase("/admin/scheduler", "https://host/admin/scheduler/", "agenda?preset=next-24-hours", "https://host/admin/scheduler/agenda?preset=next-24-hours")]
    [TestCase("/admin/scheduler", "https://host/app/admin/scheduler/", "jobs/DEFAULT/x", "https://host/app/admin/scheduler/jobs/DEFAULT/x")]
    [TestCase("/admin/scheduler", "https://host/Admin/Scheduler/", "jobs", "https://host/Admin/Scheduler/jobs")]
    [TestCase("/admin/scheduler", "https://host/admin/scheduler/", "", "https://host/admin/scheduler/")]
    // a custom path named like a page route
    [TestCase("/jobs", "https://host/", "jobs?group=a", "https://host/jobs/jobs?group=a")]
    [TestCase("/jobs", "https://host/jobs/", "jobs?group=a", "https://host/jobs/jobs?group=a")]
    // a custom path that needs percent-encoding
    [TestCase("/my path", "https://host/", "jobs?name=a%20b", "https://host/my%20path/jobs?name=a%20b")]
    [TestCase("/my path", "https://host/my%20path/", "jobs?name=a%20b", "https://host/my%20path/jobs?name=a%20b")]
    public void ToAbsoluteShouldReachTheDashboardLocationFromEitherBaseUri(string? dashboardPath, string baseUri, string subPath, string expected)
    {
        DashboardLink.ToAbsolute(baseUri, Options(dashboardPath), subPath).Should().Be(expected);
    }

    // default path: the base URI is the application root or path base; the "quartz/" prefix is not part of the address
    [TestCase(null, "https://host/quartz/agenda?preset=next-24-hours", "https://host/", "agenda?preset=next-24-hours")]
    [TestCase(null, "https://host/app/quartz/jobs?group=a&name=b", "https://host/app/", "jobs?group=a&name=b")]
    [TestCase(null, "https://host/quartz/jobs/?group=a", "https://host/", "jobs?group=a")]
    [TestCase(null, "https://host/quartz/history?page=2#misfires", "https://host/", "history?page=2")]
    [TestCase(null, "https://host/quartz", "https://host/", "")]
    [TestCase(null, "https://host/agenda?preset=next-24-hours", "https://host/", null)]
    // custom path, prerender shape
    [TestCase("/admin/scheduler", "https://host/admin/scheduler/agenda?preset=next-24-hours", "https://host/", "agenda?preset=next-24-hours")]
    [TestCase("/admin/scheduler", "https://host/app/admin/scheduler/agenda?preset=next-24-hours", "https://host/app/", "agenda?preset=next-24-hours")]
    [TestCase("/admin/scheduler", "https://host/agenda?preset=next-24-hours", "https://host/", null)]
    // custom path, interactive shape
    [TestCase("/admin/scheduler", "https://host/admin/scheduler/agenda?preset=next-24-hours", "https://host/admin/scheduler/", "agenda?preset=next-24-hours")]
    [TestCase("/admin/scheduler", "https://host/app/admin/scheduler/jobs?group=a", "https://host/app/admin/scheduler/", "jobs?group=a")]
    [TestCase("/admin/scheduler", "https://host/admin/scheduler?page=2", "https://host/admin/scheduler/", "?page=2")]
    [TestCase("/admin/scheduler", "https://host/elsewhere?page=2", "https://host/admin/scheduler/", null)]
    // a custom path named like a page route
    [TestCase("/jobs", "https://host/jobs/jobs?group=a", "https://host/", "jobs?group=a")]
    [TestCase("/jobs", "https://host/jobs/jobs?group=a", "https://host/jobs/", "jobs?group=a")]
    [TestCase("/jobs", "https://host/jobs?group=a", "https://host/jobs/", "?group=a")]
    // a custom path that needs percent-encoding
    [TestCase("/my path", "https://host/my%20path/jobs?name=a%20b", "https://host/", "jobs?name=a%20b")]
    [TestCase("/my path", "https://host/my%20path/jobs?name=a%20b", "https://host/my%20path/", "jobs?name=a%20b")]
    public void ToDashboardRelativeAddressShouldKeepTheQueryInEitherBaseUri(string? dashboardPath, string uri, string baseUri, string? expected)
    {
        DashboardLink.ToDashboardRelativeAddress(uri, baseUri, Options(dashboardPath)).Should().Be(expected);
    }

    /// <summary>
    /// A page writes its address only when the browser's says something else, and then replaces the history entry with
    /// the absolute URI, in either base URI shape.
    /// </summary>
    [TestCase(null, "https://host/", "https://host/quartz/agenda", "https://host/quartz/agenda?preset=next-24-hours")]
    [TestCase("/admin/scheduler", "https://host/", "https://host/admin/scheduler/agenda", "https://host/admin/scheduler/agenda?preset=next-24-hours")]
    [TestCase("/admin/scheduler", "https://host/app/", "https://host/app/admin/scheduler/agenda", "https://host/app/admin/scheduler/agenda?preset=next-24-hours")]
    [TestCase("/admin/scheduler", "https://host/admin/scheduler/", "https://host/admin/scheduler/agenda", "https://host/admin/scheduler/agenda?preset=next-24-hours")]
    [TestCase("/jobs", "https://host/", "https://host/jobs/agenda", "https://host/jobs/agenda?preset=next-24-hours")]
    [TestCase("/jobs", "https://host/jobs/", "https://host/jobs/agenda", "https://host/jobs/agenda?preset=next-24-hours")]
    public void ReplaceAddressShouldWriteAnAddressThatDiffers(string? dashboardPath, string baseUri, string uri, string expected)
    {
        RecordingNavigationManager navigation = new(baseUri, uri);

        DashboardLink.ReplaceAddress(navigation, Options(dashboardPath), "agenda?preset=next-24-hours").Should().BeTrue();

        navigation.Navigations.Should().Equal([(expected, true)]);
        DashboardLink.ReplaceAddress(navigation, Options(dashboardPath), "agenda?preset=next-24-hours")
            .Should().BeFalse("the browser is on the address now");
        navigation.Navigations.Should().ContainSingle();
    }

    [TestCase(null, "https://host/", "https://host/quartz/agenda?preset=next-24-hours")]
    [TestCase("/admin/scheduler", "https://host/", "https://host/admin/scheduler/agenda?preset=next-24-hours")]
    [TestCase("/admin/scheduler", "https://host/admin/scheduler/", "https://host/admin/scheduler/agenda?preset=next-24-hours")]
    [TestCase("/admin/scheduler", "https://host/", "https://host/Admin/Scheduler/agenda?preset=next-24-hours")]
    public void ReplaceAddressShouldLeaveAnAddressThatAlreadySaysIt(string? dashboardPath, string baseUri, string uri)
    {
        RecordingNavigationManager navigation = new(baseUri, uri);

        DashboardLink.ReplaceAddress(navigation, Options(dashboardPath), "agenda?preset=next-24-hours").Should().BeFalse();

        navigation.Navigations.Should().BeEmpty();
    }

    [Test]
    public void ReplaceAddressShouldCompareAsThePageDoes()
    {
        RecordingNavigationManager navigation = new("https://host/", "https://host/admin/scheduler/HISTORY?job=a");
        QuartzDashboardOptions options = Options("/admin/scheduler");
        static bool PathIgnoringCase(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

        DashboardLink.ReplaceAddress(navigation, options, "history?job=a", PathIgnoringCase).Should().BeFalse();
        DashboardLink.ReplaceAddress(navigation, options, "history?job=a").Should().BeTrue("the comparison is ordinal unless the page says otherwise");
    }

    [TestCase(null, "https://host/", "https://host/quartz/jobs/g/n")]
    [TestCase("/admin/scheduler", "https://host/", "https://host/admin/scheduler/jobs/g/n")]
    [TestCase("/admin/scheduler", "https://host/admin/scheduler/", "https://host/admin/scheduler/jobs/g/n")]
    public void NavigateToShouldPushTheAbsoluteUri(string? dashboardPath, string baseUri, string expected)
    {
        RecordingNavigationManager navigation = new(baseUri, baseUri);

        DashboardLink.NavigateTo(navigation, Options(dashboardPath), "jobs/g/n");

        navigation.Navigations.Should().Equal([(expected, false)]);
    }

    /// <summary>
    /// A relative URI from <see cref="DashboardLink.To" /> is right as an <c>href</c>, but given to
    /// <c>NavigationManager.NavigateTo</c> it is right only on the circuit: every navigation goes through
    /// <see cref="DashboardLink" /> instead (#4500).
    /// </summary>
    [Test]
    public void EveryNavigationGoesThroughDashboardLink()
    {
        string components = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Components.HistoryPageTest.DashboardStylesheet())!, "..", "..", "Components"));
        File.Exists(Path.Combine(components, "DashboardLink.cs")).Should().BeTrue("the scan reads the dashboard's components");
        Regex navigation = new(@"(?<!\bDashboardLink)\.NavigateTo\(");

        List<string> offenders = Directory.EnumerateFiles(components, "*", SearchOption.AllDirectories)
            .Where(static file => file.EndsWith(".razor", StringComparison.Ordinal) || file.EndsWith(".cs", StringComparison.Ordinal))
            .Where(static file => Path.GetFileName(file) != "DashboardLink.cs")
            .SelectMany(file => File.ReadLines(file).Select((line, index) => (File: file, Line: line, Number: index + 1)))
            .Where(entry => navigation.IsMatch(entry.Line))
            .Select(entry => Path.GetRelativePath(components, entry.File) + ":" + entry.Number)
            .ToList();

        offenders.Should().BeEmpty("a page navigates with DashboardLink.NavigateTo or DashboardLink.ReplaceAddress");
    }

    private static QuartzDashboardOptions Options(string? dashboardPath)
    {
        return dashboardPath is null ? DefaultOptions : new QuartzDashboardOptions { DashboardPath = dashboardPath };
    }

    private sealed class RecordingNavigationManager : NavigationManager
    {
        public RecordingNavigationManager(string baseUri, string uri)
        {
            Initialize(baseUri, uri);
        }

        public List<(string Uri, bool Replace)> Navigations { get; } = [];

        protected override void NavigateToCore(string uri, NavigationOptions options)
        {
            Navigations.Add((uri, options.ReplaceHistoryEntry));
            Uri = ToAbsoluteUri(uri).AbsoluteUri;
        }
    }
}
