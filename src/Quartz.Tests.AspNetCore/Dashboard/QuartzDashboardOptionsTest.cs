
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Quartz.Tests.AspNetCore.Dashboard;

public class QuartzDashboardOptionsTest
{
    [TestCase("/quartz", "/quartz")]
    [TestCase("/quartz/", "/quartz")]
    [TestCase("/my-api/quartz", "/my-api/quartz")]
    [TestCase("/my-api/quartz/", "/my-api/quartz")]
    [TestCase("my-api/quartz", "/my-api/quartz")]
    [TestCase("/", "/quartz")]
    [TestCase("", "/quartz")]
    [TestCase("   ", "/quartz")]
    public void TrimmedDashboardPathShouldNormalize(string configured, string expected)
    {
        new QuartzDashboardOptions { DashboardPath = configured }.TrimmedDashboardPath.Should().Be(expected);
    }

    [TestCase("/quartz", false)]
    [TestCase("/QUARTZ/", false)]
    [TestCase("quartz", false)]
    [TestCase("/", false)]
    [TestCase("", false)]
    [TestCase("/my-api/quartz", true)]
    [TestCase("/scheduler", true)]
    public void HasCustomDashboardPathShouldCompareAgainstDefault(string configured, bool expected)
    {
        new QuartzDashboardOptions { DashboardPath = configured }.HasCustomDashboardPath.Should().Be(expected);
    }

    [TestCase("/quartz", "/quartz")]
    [TestCase("/my-api/quartz", "/my-api/quartz")]
    [TestCase("/my path", "/my%20path")]
    [TestCase("/työt", "/ty%C3%B6t")]
    public void EscapedDashboardPathShouldPercentEncode(string configured, string expected)
    {
        new QuartzDashboardOptions { DashboardPath = configured }.EscapedDashboardPath.Should().Be(expected);
    }

    [Test]
    public void DerivedPathValuesShouldFollowDashboardPathChanges()
    {
        // the derived values are cached; the cache must track option mutations during configuration
        var options = new QuartzDashboardOptions();
        options.HasCustomDashboardPath.Should().BeFalse();

        options.DashboardPath = "/ops";
        options.TrimmedDashboardPath.Should().Be("/ops");
        options.EscapedDashboardPath.Should().Be("/ops");
        options.HasCustomDashboardPath.Should().BeTrue();
    }

    [Test]
    public void HistoryIsBoundedByAgeAndByCountOutOfTheBox()
    {
        var options = new QuartzDashboardOptions();

        options.HistoryRetention.Should().Be(TimeSpan.FromHours(24),
            "an application that configures nothing still has to stop showing executions from an "
            + "arbitrary distance in the past");
        options.HistoryMaxEntriesPerScheduler.Should().Be(2000, "the count bound is what it has always been");
    }

    [TestCase(0)]
    [TestCase(-1)]
    public void ARetentionWindowThatIsNotPositiveIsRejectedAtStartup(int hours)
    {
        var act = () => Build(options => options.HistoryRetention = TimeSpan.FromHours(hours));

        act.Should().Throw<OptionsValidationException>().WithMessage("*HistoryRetention*",
            "a window of zero forgets every execution the moment it is recorded, which looks exactly "
            + "like a history plugin that was never installed");
    }

    [Test]
    public void ACapOfZeroIsRejectedAtStartup()
    {
        var act = () => Build(options => options.HistoryMaxEntriesPerScheduler = 0);

        act.Should().Throw<OptionsValidationException>().WithMessage("*HistoryMaxEntriesPerScheduler*");
    }

    /// <summary>
    /// The way back to the application is a path in it, under its path base as the dashboard's own path is, or an
    /// absolute web address (#4506).
    /// </summary>
    [TestCase(null)]
    [TestCase("/admin")]
    [TestCase("/")]
    [TestCase("https://admin.example/ops")]
    [TestCase("http://localhost:5000/")]
    public void TheWayBackIsAPathOrAnAbsoluteWebAddress(string? path)
    {
        var act = () => Build(options => options.ApplicationPath = path);

        act.Should().NotThrow();
    }

    /// <summary>
    /// Anything else is refused at startup, naming it: a relative path would resolve against the dashboard's own
    /// address, <c>//host</c> and <c>/\host</c> are another site to a browser, and another scheme is not a page. So is
    /// a value with whitespace or a control character in it: a browser drops a tab or a line break from an address
    /// before reading it, so <c>/&lt;tab&gt;/host</c> is <c>//host</c> to it.
    /// </summary>
    [TestCase("admin")]
    [TestCase("//evil.example")]
    [TestCase("/\\evil.example")]
    [TestCase("javascript:alert(1)")]
    [TestCase("ftp://files.example/")]
    [TestCase("/\t/evil.example")]
    [TestCase("/\n/evil.example")]
    [TestCase("/ admin")]
    [TestCase("/admin\u0000")]
    [TestCase("https://admin.example/o ps")]
    public void AnyOtherWayBackIsRefusedAtStartupNamingIt(string path)
    {
        var act = () => Build(options => options.ApplicationPath = path);

        act.Should().Throw<OptionsValidationException>()
            .Which.Message.Should().Contain("ApplicationPath").And.Contain("'" + path + "'");
    }

    [Test]
    public void TheDefaultsPassValidation()
    {
        var act = () => Build(_ => { });

        act.Should().NotThrow();
    }

    private static QuartzDashboardOptions Build(Action<QuartzDashboardOptions> configure)
    {
        ServiceCollection services = new();
        services.AddQuartzDashboard(configure);

        using ServiceProvider provider = services.BuildServiceProvider();
        return provider.GetRequiredService<IOptions<QuartzDashboardOptions>>().Value;
    }
}
