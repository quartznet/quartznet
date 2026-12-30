using System.Text.RegularExpressions;

using AngleSharp.Dom;

using Bunit;

using FakeItEasy;

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;

using Quartz.Dashboard.Components.Layout;
using Quartz.Dashboard.Components.Shared;
using Quartz.Dashboard.Services;
using Quartz.Tests.AspNetCore.Dashboard.Support;
using Quartz.Tests.AspNetCore.Support;

namespace Quartz.Tests.AspNetCore.Dashboard.Components;

/// <summary>
/// The pieces every page is built out of, and the shell they sit in.
/// </summary>
public class SharedComponentsTest
{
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

    [Test]
    public void AToastAppearsWhenOneIsRaisedAndGoesWhenItIsDismissed()
    {
        IRenderedComponent<ToastHost> host = context.Render<ToastHost>();
        host.Markup.Should().BeEmpty("nothing has happened yet");

        host.InvokeAsync(() => context.Toasts.Error("the scheduler refused")).Wait();

        host.Find(".qz-toast").ClassList.Should().Contain("qz-toast-error",
            "a failure and a success must not look alike");
        host.Find(".qz-toast span").TextContent.Should().Be("the scheduler refused");

        host.Find(".qz-toast-close").Click();

        host.FindAll(".qz-toast").Should().BeEmpty();
    }

    [Test]
    public void AWarningToastLooksLikeNeitherAFailureNorASuccess()
    {
        IRenderedComponent<ToastHost> host = context.Render<ToastHost>();

        host.InvokeAsync(() => context.Toasts.Warning("nothing was sent")).Wait();

        host.Find(".qz-toast").ClassList.Should().Contain("qz-toast-warning",
            "the page declined to send something, which is neither a failure nor a success");
    }

    [TestCase(0, "1s ago")]
    [TestCase(45, "45s ago")]
    [TestCase(90, "1m ago")]
    [TestCase(3 * 60 * 60, "3h ago")]
    [TestCase(50 * 60 * 60, "2d ago")]
    public void TimeAgoNamesTheLargestUnitThatStillMeansSomething(int secondsAgo, string expected)
    {
        IRenderedComponent<TimeAgo> timeAgo = context.Render<TimeAgo>(parameters => parameters
            .Add(x => x.Timestamp, DateTimeOffset.UtcNow.AddSeconds(-secondsAgo)));

        timeAgo.Find(".qz-time-ago").TextContent.Should().Be(expected);
    }

    [Test]
    public void ATimestampInTheFutureDoesNotCountBackwards()
    {
        IRenderedComponent<TimeAgo> timeAgo = context.Render<TimeAgo>(parameters => parameters
            .Add(x => x.Timestamp, DateTimeOffset.UtcNow.AddMinutes(10)));

        timeAgo.Find(".qz-time-ago").TextContent.Should().Be("1s ago",
            "clock skew between a scheduler and the dashboard must not render as '-9m ago'");
    }

    [Test]
    public void AMissingTimestampSaysNever()
    {
        IRenderedComponent<TimeAgo> timeAgo = context.Render<TimeAgo>();

        timeAgo.Find(".qz-time-ago").TextContent.Should().Be("never");
    }

    [Test]
    public void AnErrorAlertOffersARetryOnlyWhenThereIsSomethingToRetry()
    {
        IRenderedComponent<ErrorAlert> withoutRetry = context.Render<ErrorAlert>(parameters => parameters
            .Add(x => x.Message, "it failed"));
        withoutRetry.FindAll("button").Should().BeEmpty();

        int retries = 0;
        IRenderedComponent<ErrorAlert> withRetry = context.Render<ErrorAlert>(parameters => parameters
            .Add(x => x.Message, "it failed")
            .Add(x => x.OnRetry, EventCallback.Factory.Create(this, () => retries++)));

        withRetry.Find("button").ClassList.Should().NotContain("qz-button-danger", "Retry is a way on, not a danger: it is outlined");
        withRetry.Find("button").Click();
        retries.Should().Be(1);
    }

    /// <summary>
    /// A thing the scheduler does not hold is not a failure: no retry brings it back. Under a header that says it is not
    /// found, the page's main content says what was looked for, in the scheduler's words, which name the key, and the
    /// way on, the thing's listing.
    /// </summary>
    [Test]
    public void AThingThatIsNotThereIsSaidWithTheWayToItsListing()
    {
        IRenderedComponent<NotFoundState> notFound = context.Render<NotFoundState>(parameters => parameters
            .Add(x => x.Message, "Job 'billing.gone' was not found.")
            .Add(x => x.ListingPath, "jobs")
            .Add(x => x.ListingLabel, "All jobs"));

        IElement state = notFound.Find("[data-testid=not-found]");
        state.HasAttribute("data-qz-main").Should().BeTrue("it stands in for the page's main content");
        state.QuerySelector(".qz-empty-state-title")!.TextContent.Should().Be("Job 'billing.gone' was not found.");
        state.QuerySelectorAll(".qz-empty-state-text").Should().BeEmpty("one line says it; the header says that it is not found");
        IElement link = state.QuerySelector("a")!;
        link.GetAttribute("href").Should().Be("quartz/jobs");
        link.TextContent.Should().Be("All jobs");
        notFound.FindAll("button").Should().BeEmpty("there is nothing to retry");
    }

    [Test]
    public void AnErrorAlertWithNothingToSayRendersNothing()
    {
        IRenderedComponent<ErrorAlert> alert = context.Render<ErrorAlert>();

        alert.Markup.Should().BeEmpty("an empty alert box is a rendering fault a reader cannot act on");
    }

    [TestCase(23, 1, "1 2 3 4 5 … 23")]
    [TestCase(23, 3, "1 2 3 4 5 … 23")]
    [TestCase(23, 4, "1 2 3 4 5 … 23")]
    [TestCase(23, 5, "1 … 4 5 6 … 23")]
    [TestCase(23, 12, "1 … 11 12 13 … 23")]
    [TestCase(23, 19, "1 … 18 19 20 … 23")]
    [TestCase(23, 20, "1 … 19 20 21 22 23")]
    [TestCase(23, 21, "1 … 19 20 21 22 23")]
    [TestCase(23, 23, "1 … 19 20 21 22 23")]
    [TestCase(2, 1, "1 2")]
    [TestCase(7, 4, "1 2 3 4 5 6 7")]
    [TestCase(8, 1, "1 2 3 4 5 … 8")]
    [TestCase(8, 4, "1 2 3 4 5 … 8")]
    [TestCase(8, 5, "1 … 4 5 6 7 8")]
    [TestCase(8, 8, "1 … 4 5 6 7 8")]
    public void ThePagerKeepsTheFirstAndLastPagesInAFixedRowOfSlots(int totalPages, int currentPage, string expected)
    {
        IRenderedComponent<Pagination> pager = RenderPager(totalPages, currentPage);

        List<string> slots = pager.TextOfAll(".qz-pagination-controls > *");
        slots.First().Should().Be("Prev");
        slots.Last().Should().Be("Next");
        string.Join(" ", slots.Skip(1).SkipLast(1)).Should().Be(expected,
            "the row keeps one width as the reader moves, so the buttons stay under the pointer");
    }

    [Test]
    public void ThePagerKeepsAWindowOfPagesWhenTheCurrentOneIsPastTheEnd()
    {
        List<int> requested = [];
        IRenderedComponent<Pagination> pager = context.Render<Pagination>(parameters => parameters
            .Add(x => x.TotalItems, 23 * 25)
            .Add(x => x.PageSize, 25)
            .Add(x => x.CurrentPage, 30)
            .Add(x => x.OnPageChanged, EventCallback.Factory.Create<int>(this, requested.Add)));

        pager.TextOfAll(".qz-pagination-controls button").Should().Equal(["Prev", "1", "19", "20", "21", "22", "23", "Next"],
            "a listing that shrank under the reader still needs a way back to the pages that are left");
        pager.Find(".qz-pagination-info").TextContent.Should().Be("Page 23 of 23", "there is no page 30 of 23 to be on");
        pager.Find("[aria-current=page]").TextContent.Trim().Should().Be("23");

        pager.FindAll("button").First(button => button.TextContent.Trim() == "Prev").Click();
        requested.Should().Equal([22], "Prev steps back from the last page there is, not from one past it");
    }

    [Test]
    public void ThePagerGroupsItsButtonsAndSaysWhichPageOfHowMany()
    {
        IRenderedComponent<Pagination> pager = RenderPager(totalPages: 23, currentPage: 5);

        pager.Find("nav.qz-pagination").GetAttribute("aria-label").Should().Be("Pagination");
        pager.FindAll("nav.qz-pagination > button").Should().BeEmpty(
            "a button straight under the bar is spread across the full width with the space between");
        pager.FindAll(".qz-pagination-controls button").Should().HaveCount(7, "Prev, five pages and Next");
        pager.Find(".qz-pagination-info").TextContent.Should().Be("Page 5 of 23");
    }

    [Test]
    public void OnlyTheCurrentPageIsMarkedCurrent()
    {
        IRenderedComponent<Pagination> pager = RenderPager(totalPages: 23, currentPage: 12);

        pager.FindAll("[aria-current]").Select(button => (button.TextContent.Trim(), button.GetAttribute("aria-current")))
            .Should().Equal([("12", "page")], "a screen reader names the page the reader is on, and no other");
    }

    [Test]
    public void TheEllipsisIsNotSomethingToPress()
    {
        IRenderedComponent<Pagination> pager = RenderPager(totalPages: 23, currentPage: 12);

        pager.FindAll(".qz-pagination-ellipsis").Should().HaveCount(2)
            .And.AllSatisfy(gap => gap.TagName.Should().Be("SPAN"));
        pager.TextOfAll(".qz-pagination-controls button").Should().NotContain("…",
            "the skipped pages are not one page, so there is nowhere for a press to go");
    }

    [TestCase(1, true, false)]
    [TestCase(12, false, false)]
    [TestCase(23, false, true)]
    public void PrevAndNextAreDisabledAtTheEnds(int currentPage, bool prevDisabled, bool nextDisabled)
    {
        IRenderedComponent<Pagination> pager = RenderPager(totalPages: 23, currentPage);

        IReadOnlyList<IElement> buttons = pager.FindAll(".qz-pagination-controls button");
        buttons[0].HasAttribute("disabled").Should().Be(prevDisabled);
        buttons[^1].HasAttribute("disabled").Should().Be(nextDisabled);
    }

    [Test]
    public void ThePagerDisappearsWhenEverythingFitsOnOnePage()
    {
        IRenderedComponent<Pagination> pager = context.Render<Pagination>(parameters => parameters
            .Add(x => x.TotalItems, 3)
            .Add(x => x.PageSize, 25));

        pager.Markup.Should().BeEmpty();
    }

    [Test]
    public void ThePagerRefusesToLeaveTheRange()
    {
        List<int> requested = [];
        IRenderedComponent<Pagination> pager = context.Render<Pagination>(parameters => parameters
            .Add(x => x.TotalItems, 30)
            .Add(x => x.PageSize, 25)
            .Add(x => x.CurrentPage, 1)
            .Add(x => x.OnPageChanged, EventCallback.Factory.Create<int>(this, requested.Add)));

        pager.FindAll("button").First(button => button.TextContent.Trim() == "Prev").Click();
        pager.FindAll("button").First(button => button.TextContent.Trim() == "1").Click();
        requested.Should().BeEmpty("neither goes anywhere, so neither should reload the listing");

        pager.FindAll("button").First(button => button.TextContent.Trim() == "Next").Click();
        requested.Should().Equal([2]);
    }

    private IRenderedComponent<Pagination> RenderPager(int totalPages, int currentPage)
    {
        return context.Render<Pagination>(parameters => parameters
            .Add(x => x.TotalItems, totalPages * 25)
            .Add(x => x.PageSize, 25)
            .Add(x => x.CurrentPage, currentPage));
    }

    [Test]
    public void TheKeyBadgeShowsTheKeyTheWayQuartzWritesIt()
    {
        IRenderedComponent<KeyBadge> badge = context.Render<KeyBadge>(parameters => parameters
            .Add(x => x.GroupName, "reports")
            .Add(x => x.ItemName, "nightly"));

        badge.Find(".qz-key-badge-value").TextContent.Should().Be("reports.nightly");
        badge.Find(".qz-key-badge").GetAttribute("title").Should().Be("reports.nightly",
            "the whole key is on hover as well");
        badge.FindAll("a").Should().BeEmpty("a key given no page to lead to is not a link");
    }

    /// <summary>
    /// A key that leads to its page is a link, and its copy button stands beside the link, not inside it: a listing
    /// wrapped the whole badge in a link, which put a button inside an <c>a</c> and read "Copy key" as part of the
    /// link's name.
    /// </summary>
    [Test]
    public void AKeyThatLeadsToItsPageIsALinkBesideItsCopyButton()
    {
        IRenderedComponent<KeyBadge> badge = context.Render<KeyBadge>(parameters => parameters
            .Add(x => x.GroupName, "reports")
            .Add(x => x.ItemName, "nightly")
            .Add(x => x.Href, "quartz/triggers/reports/nightly")
            .Add(x => x.LinkTestId, "key-link"));

        IElement link = badge.Find("a");
        link.GetAttribute("href").Should().Be("quartz/triggers/reports/nightly");
        link.GetAttribute("data-testid").Should().Be("key-link");
        link.ClassList.Should().Contain("qz-key-badge-value", "the link is the key's text, which the listings wrap");
        link.TextContent.Should().Be("reports.nightly", "the link's name is the key alone");
        badge.ControlsInsideLinks().Should().BeEmpty();
        badge.Find(".qz-key-badge-copy").ParentElement.Should().BeSameAs(link.ParentElement, "the copy button is the link's sibling");
    }

    /// <summary>
    /// The copy button is an icon, so it says what it does in its name and title, the same words in both, and says it
    /// copied the same way: by its name and title, by a check mark in place of the copy icon, and in a polite live
    /// region beside it, since a name that changes under the focus is not read out. A copy the browser refused leaves it
    /// as it was, and announces nothing.
    /// </summary>
    [TestCase(true, "Key copied", "check", TestName = "TheKeyBadgeSaysWhenItHasCopiedTheKey")]
    [TestCase(false, "Copy key", "copy", TestName = "TheKeyBadgeStaysACopyButtonWhenTheCopyIsRefused")]
    public void TheKeyBadgesCopyButtonSaysWhatItDid(bool copied, string name, string icon)
    {
        context.JSInterop.Setup<bool>("quartzDashboardClipboard.copyText", "reports.nightly").SetResult(copied);
        IRenderedComponent<KeyBadge> badge = context.Render<KeyBadge>(parameters => parameters
            .Add(x => x.GroupName, "reports")
            .Add(x => x.ItemName, "nightly"));
        badge.Find(".qz-key-badge-copy").GetAttribute("aria-label").Should().Be("Copy key");

        badge.Find(".qz-key-badge-copy").Click();

        badge.WaitForAssertion(() =>
        {
            IElement button = badge.Find(".qz-key-badge-copy");
            button.GetAttribute("aria-label").Should().Be(name);
            button.GetAttribute("title").Should().Be(name, "the tooltip and the name say the same thing");
            button.QuerySelector("svg.qz-icon")!.GetAttribute("data-icon").Should().Be(icon);
            button.ClassList.Contains("qz-key-badge-copied").Should().Be(copied, "the check is drawn in the success colour");
            IElement status = badge.Find("[data-testid=key-copied-status]");
            status.GetAttribute("aria-live").Should().Be("polite");
            status.TextContent.Trim().Should().Be(copied ? "Key copied" : string.Empty,
                "the region was there, empty, before the copy, so the words put in it are announced");
        });
        context.JSInterop.VerifyInvoke("quartzDashboardClipboard.copyText");
    }

    /// <summary>
    /// A listing never cuts a key short: one too long for its column wraps, between the key's words, which the badge
    /// marks as break opportunities, and only a word longer than the column breaks inside. Two keys that differ only
    /// at their end stay apart.
    /// </summary>
    [Test]
    public void AListingWrapsAKeyItCannotFitRatherThanCuttingIt()
    {
        IRenderedComponent<KeyBadge> badge = context.Render<KeyBadge>(parameters => parameters
            .Add(x => x.GroupName, "demo")
            .Add(x => x.ItemName, "demoBlockingJobTrigger2"));

        badge.Find(".qz-key-badge-value").InnerHtml.Should().Be("demo.<wbr>demo<wbr>Blocking<wbr>Job<wbr>Trigger2",
            "the line breaks after the group's dot and between the name's words, not wherever it runs out");
        badge.Find(".qz-key-badge-value").TextContent.Should().Be("demo.demoBlockingJobTrigger2", "the breaks add no text");

        string listingKey = Rule(File.ReadAllText(HistoryPageTest.DashboardStylesheet()), ".qz-entity-table td.qz-col-key .qz-key-badge-value");
        listingKey.Should().Contain("white-space: normal;").And.Contain("overflow-wrap: anywhere;",
            "the Jobs and Triggers listings wrap a key, inside its name when it must, and never end it with an ellipsis");
        listingKey.Should().Contain("text-overflow: clip;");
    }

    /// <summary>
    /// Every key badge carries its break opportunities, and Chromium breaks at a <c>&lt;wbr&gt;</c> even under
    /// <c>white-space: nowrap</c>: a key in a detail page's header, on History or on Execution detail wrapped although
    /// it keeps one line there. The stylesheet switches them off, and back on in each listing that wraps a key.
    /// </summary>
    [TestCase(".qz-entity-table td.qz-col-key .qz-key-badge-value")]
    [TestCase(".qz-executing-table td.qz-col-key .qz-key-badge-value")]
    [TestCase(".qz-agenda-table td.qz-agenda-col-key .qz-key-badge-value")]
    [TestCase(".qz-job-triggers-table td.qz-col-key .qz-key-badge-value")]
    public void OnlyAListingBreaksAKeyBetweenItsWords(string listingKey)
    {
        string css = File.ReadAllText(HistoryPageTest.DashboardStylesheet());

        Rule(css, ".qz-key-badge-value wbr").Should().Contain("display: none;",
            "a key outside a listing keeps one line, which Chromium does not grant a <wbr> under nowrap");
        Rule(css, listingKey).Should().Contain("white-space: normal;", "the listing wraps a key too long for its column");
        Rule(css, listingKey + " wbr").Should().Contain("display: inline;", "a listing breaks a long key between its words");
    }

    /// <summary>
    /// Where a key may break: after a separator, which stays on the line it ends; before a capital that follows a
    /// lower-case letter or a digit; and before the last capital of an upper-case run, so an acronym stays whole.
    /// </summary>
    [TestCase("demo", "demoBlockingJobTrigger", "demo.|demo|Blocking|Job|Trigger", TestName = "AKeyBreaksBetweenTheWordsOfACamelCaseName")]
    [TestCase("reports", "FlakyReportHourly", "reports.|Flaky|Report|Hourly", TestName = "AKeyBreaksBetweenTheWordsOfAPascalCaseName")]
    [TestCase("batch", "nightly_report_job", "batch.|nightly_|report_|job", TestName = "AKeyBreaksAfterEachUnderscore")]
    [TestCase("batch", "nightly-report-job", "batch.|nightly-|report-|job", TestName = "AKeyBreaksAfterEachHyphen")]
    [TestCase("billing", "ledger.month.close", "billing.|ledger.|month.|close", TestName = "AKeyBreaksAfterEachDotOfADottedName")]
    [TestCase("imports", "XMLParserJob", "imports.|XML|Parser|Job", TestName = "AKeyKeepsAnAcronymWholeAndBreaksBeforeTheWordAfterIt")]
    [TestCase("imports", "job2Report2024Q4", "imports.|job2|Report2024|Q4", TestName = "AKeyBreaksBeforeACapitalAfterADigitButNotBeforeADigit")]
    [TestCase("DEFAULT", "Combined Configuration Trigger", "DEFAULT.|Combined |Configuration |Trigger", TestName = "AKeyBreaksAfterEachSpace")]
    [TestCase("ops", "exports/daily", "ops.|exports/|daily", TestName = "AKeyBreaksAfterASlash")]
    [TestCase("UPPER", "NIGHTLY", "UPPER.|NIGHTLY", TestName = "AnAllCapitalKeyBreaksOnlyAfterItsGroup")]
    public void AKeyMayBreakOnlyBetweenItsWords(string group, string name, string pieces)
    {
        IRenderedComponent<KeyBadge> badge = context.Render<KeyBadge>(parameters => parameters
            .Add(x => x.GroupName, group)
            .Add(x => x.ItemName, name));

        IElement value = badge.Find(".qz-key-badge-value");
        value.InnerHtml.Should().Be(pieces.Replace("|", "<wbr>", StringComparison.Ordinal));
        value.TextContent.Should().Be(group + "." + name, "the text is the key exactly");
        badge.Find(".qz-key-badge").GetAttribute("title").Should().Be(group + "." + name, "and so is the title");
    }

    [Test]
    public void TheShellRendersTheNavigationTheHeaderAndThePage()
    {
        IRenderedComponent<DashboardLayout> layout = context.Render<DashboardLayout>(parameters => parameters
            .Add(x => x.Body, builder => builder.AddMarkupContent(0, "<p id=\"page-body\">the page</p>")));

        layout.Find("#page-body").TextContent.Should().Be("the page");
        layout.FindAll(".qz-sidebar-nav a").Should().NotBeEmpty("the navigation is part of the shell");
        layout.Find(".qz-dashboard").GetAttribute("data-theme").Should().Be("system",
            "the theme is applied to the shell, so every page follows it");
    }

    [Test]
    public void TheShellResetsContentScrollOnAPathChangeAndKeepsItOnAQueryChange()
    {
        // The shell scrolls .qz-content, not the window. Blazor's own top-of-page reset only reaches the
        // window, so a path change must ask for scrollTop = 0; paging and filters must not.
        context.Navigate("/quartz/jobs");
        IRenderedComponent<DashboardLayout> layout = context.Render<DashboardLayout>(parameters => parameters
            .Add(x => x.Body, builder => builder.AddMarkupContent(0, "<p>the page</p>")));

        int resetsBeforePathChange = CountContentScrollResets();
        context.Navigate("/quartz/jobs/reports/job-1");

        layout.WaitForAssertion(() =>
            CountContentScrollResets().Should().Be(resetsBeforePathChange + 1,
                "opening a detail page from a scrolled listing must start at the top of the content panel"));

        int resetsBeforeQueryChange = CountContentScrollResets();
        context.Navigate("/quartz/jobs/reports/job-1?from=timeline");

        CountContentScrollResets().Should().Be(resetsBeforeQueryChange,
            "a query-only change is paging or a filter, and those keep the scroll offset");
    }

    /// <summary>
    /// At a phone's width the header's controls wrap and shrink rather than widening the shell, the grid
    /// column holding the page stays at the viewport's width, and a group name with no break in it breaks
    /// anywhere in its heading. The fixed-layout listings keep their key columns and scroll, and a page's own
    /// header row wraps (#4345). A browser measures this; the rules that make it so are pinned here.
    /// </summary>
    [Test]
    public void TheHeaderTheHeadingsAndTheListingsGiveWayAtAPhonesWidth()
    {
        string css = File.ReadAllText(HistoryPageTest.DashboardStylesheet());

        Rule(css, ".qz-header").Should().Contain("flex-wrap: wrap;",
            "the time zone and theme pickers move under the scheduler when one row is too wide");
        Rule(css, ".qz-header-left").Should().Contain("min-width: 0;");
        Rule(css, ".qz-header-right").Should().Contain("min-width: 0;");
        Rule(css, ".qz-header-control").Should().Contain("min-width: 0;",
            "a picker shrinks to its select's minimum width rather than holding the header open");
        Rule(css, ".qz-header-control-label").Should().Contain("white-space: nowrap;",
            "a label keeps to one line and its select is what shrinks");
        Rule(css, ".qz-scheduler-selector").Should().Contain("flex-wrap: wrap;",
            "the scheduler's status moves under its picker");
        Rule(css, ".qz-main").Should().Contain("min-width: 0;",
            "the grid column is the viewport's width, not that of the widest thing in it");
        Rule(css, ".qz-section > h2").Should().Contain("overflow-wrap: anywhere;",
            "a long unbroken group name breaks rather than widening the page");
        Rule(css, ".qz-group-heading > h2").Should().Contain("overflow-wrap: anywhere;",
            "a listing's group heading shares a row with the group's state and actions, and breaks the same way");

        // With the column no wider than the viewport, a fixed-layout table's key columns get what its fixed
        // columns leave, which on a phone is nothing: below 1440px History fixes 604px. JobsPageTest holds Jobs.
        NarrowMinWidth(css, 1439, ".qz-history-table").Should().BeGreaterThanOrEqualTo(604 + 2 * 184,
            "the job's and the trigger's keys keep 11.5rem each and the table scrolls instead; HistoryPageTest holds every step");

        css.Should().MatchRegex(@"@media \(max-width: 640px\) \{\s*\.qz-page-header \{[^}]*grid-template-columns: minmax\(0, 1fr\);[^@]*\.qz-page-header-actions \{[^}]*grid-row: 2;",
            "on a phone a page's actions go under its title rather than pushing Refresh off the screen");
        Rule(css, ".qz-page-header-below").Should().Contain("grid-row: 2;",
            "on a wide screen a description sits under the title, so a long one never pushes the title and the actions apart");
    }

    /// <summary>
    /// At 1440px with the sidebar open the header keeps to one row because the time zone and theme selects keep
    /// to the header's 110px floor. Unscoped, that floor ties the shared picker style's 180px, which comes later
    /// and wins, and the theme holds "System" in 180px.
    /// </summary>
    [Test]
    public void TheHeadersSelectsKeepToTheHeadersFloorRatherThanThePickerStyles()
    {
        string css = File.ReadAllText(HistoryPageTest.DashboardStylesheet());

        Rule(css, ".qz-scheduler-select").Should().Contain("min-width: 180px;");
        Rule(css, ".qz-header .qz-header-select").Should().Contain("min-width: 110px;",
            "two classes outrank the picker style's one wherever it comes in the stylesheet");
    }

    /// <summary>
    /// A table that scrolls inside its card fades out at each edge that has more past it, and only while there is more.
    /// The browser check of #4440 found Currently Executing's actions cut at the card's edge at 1024 px, with nothing to
    /// say that the card scrolls. The scroll position drives the fade, which a browser measures; the rules are pinned here.
    /// The table is masked, never its scroller: the browser check of the first version found a masked scroller's
    /// scrollbar faded at its end.
    /// </summary>
    [Test]
    public void ATableThatScrollsInsideItsCardFadesAtEachEdgeThatHasMore()
    {
        string css = File.ReadAllText(HistoryPageTest.DashboardStylesheet());

        Match supports = Regex.Match(css, @"@supports \(animation-timeline: scroll\(\)\) \{(.*?)\n\}", RegexOptions.Singleline);
        supports.Success.Should().BeTrue("a browser without scroll-driven animations keeps the cut alone");
        string fades = supports.Groups[1].Value;

        Match tables = Regex.Match(fades, @"\.qz-table-scroll > table,\s*\.qz-triggers-listing > table \{([^}]*)\}");
        tables.Success.Should().BeTrue("the tables of the shared scroller and of the Triggers listing's own both fade");
        tables.Groups[1].Value.Should().Contain("mask-image:")
            .And.Contain("animation-timeline: scroll(nearest inline);", "the scroller's horizontal position drives the fade");
        fades.Should().MatchRegex(@"\.qz-table-scroll > table:has\(:focus-visible\),\s*\.qz-triggers-listing > table:has\(:focus-visible\) \{\s*mask-image: none;",
            "while the keyboard is on a control inside, no focus ring is faded");

        // Every rule in the stylesheet that sets a mask, selector by selector, comments taken out: one that names a
        // scroller selects the table inside it.
        string[] scrollers = [".qz-table-scroll", ".qz-triggers-listing", ".qz-action-log-scroll", ".qz-executing-scroll", ".qz-agenda-listing"];
        string rules = Regex.Replace(css, @"/\*.*?\*/", "", RegexOptions.Singleline);
        List<string> maskedScrollers = Regex.Matches(rules, @"([^{}]+)\{[^{}]*\bmask[^{}]*\}")
            .SelectMany(static rule => rule.Groups[1].Value.Split(','))
            .Select(static selector => selector.Trim())
            .Where(selector => scrollers.Any(scroller => selector.Contains(scroller, StringComparison.Ordinal))
                && !Regex.IsMatch(selector, @"> table(:[\w-]+(\([^)]*\))?)*$"))
            .ToList();
        maskedScrollers.Should().BeEmpty("a mask on a scroller fades its scrollbar, a card's border and shadow, and its own focus ring");

        css.Should().MatchRegex(@"@property --qz-table-scroll-before \{[^}]*initial-value: 0px;",
            "a table that fits its card has no scroll timeline, and so no fade");
        css.Should().MatchRegex(@"@property --qz-table-scroll-after \{[^}]*initial-value: 0px;");
    }

    private static int NarrowMinWidth(string css, int breakpoint, string selector)
    {
        Match rule = Regex.Match(css, @"@media \(max-width: " + breakpoint + @"px\) \{\s*" + Regex.Escape(selector) + @" \{\s*min-width: (\d+)px;");
        rule.Success.Should().BeTrue("below " + breakpoint + "px " + selector + " has a minimum width");
        return int.Parse(rule.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
    }

    private static string Rule(string css, string selector)
    {
        Match rule = Regex.Match(css, "(?m)^" + Regex.Escape(selector) + @" \{([^}]*)\}");
        rule.Success.Should().BeTrue("the stylesheet defines " + selector);
        return rule.Groups[1].Value;
    }

    private int CountContentScrollResets()
    {
        return context.JSInterop.Invocations.Count(invocation =>
            invocation.Identifier == "quartzDashboardDom.resetScrollTop");
    }

    [Test]
    public void ChoosingAThemeAppliesItAndRemembersIt()
    {
        IRenderedComponent<DashboardLayout> layout = context.Render<DashboardLayout>(parameters => parameters
            .Add(x => x.Body, builder => builder.AddMarkupContent(0, "<p>the page</p>")));

        layout.Find("#qz-theme-select").Change("dark");

        layout.Find(".qz-dashboard").GetAttribute("data-theme").Should().Be("dark");
        context.SchedulerState.SelectedTheme.Should().Be("dark");
        context.JSInterop.VerifyInvoke("quartzDashboardPrefs.set")
            .Arguments.Should().Equal(["qz_theme", "dark"],
                "the preference has to survive the next page load, which is what the cookie is for");
    }

    [Test]
    public void CollapsingTheSidebarNarrowsTheRailAndRemembersIt()
    {
        IRenderedComponent<DashboardLayout> layout = context.Render<DashboardLayout>(parameters => parameters
            .Add(x => x.Body, builder => builder.AddMarkupContent(0, "<p>the page</p>")));

        layout.Find(".qz-layout").ClassList.Should().NotContain("qz-sidebar-collapsed");
        layout.Find(".qz-sidebar-toggle").GetAttribute("aria-expanded").Should().Be("true");

        layout.Find(".qz-sidebar-toggle").Click();

        layout.WaitForAssertion(() =>
        {
            layout.Find(".qz-layout").ClassList.Should().Contain("qz-sidebar-collapsed");
            layout.Find(".qz-sidebar-toggle").GetAttribute("aria-expanded").Should().Be("false");
            context.JSInterop.VerifyInvoke("quartzDashboardPrefs.set")
                .Arguments.Should().Equal(["qz_sidebar_collapsed", "1"],
                    "the rail width has to survive the next page load");
        });
    }

    [Test]
    public void AStoredCollapsedPreferenceRestoresTheNarrowRail()
    {
        context.JSInterop.Setup<string?>("quartzDashboardPrefs.get", "qz_sidebar_collapsed").SetResult("1");

        IRenderedComponent<DashboardLayout> layout = context.Render<DashboardLayout>(parameters => parameters
            .Add(x => x.Body, builder => builder.AddMarkupContent(0, "<p>the page</p>")));

        layout.WaitForAssertion(() =>
        {
            layout.Find(".qz-layout").ClassList.Should().Contain("qz-sidebar-collapsed",
                "a remembered collapse has to come back after the preference is read");
            layout.Find(".qz-sidebar-toggle").GetAttribute("aria-expanded").Should().Be("false");
        });
    }

    [Test]
    public void ChoosingATimeZoneRefreshesEveryTimestampOnThePage()
    {
        // The fixture pins the zone to UTC, so any other installed zone is a change.
        string otherZoneId = TimeZoneInfo.GetSystemTimeZones()
            .First(zone => !string.Equals(zone.Id, TimeZoneInfo.Utc.Id, StringComparison.Ordinal))
            .Id;
        int displayChanges = 0;
        int schedulerChanges = 0;
        context.SchedulerState.OnDisplayChanged += (_, _) => displayChanges++;
        context.SchedulerState.OnSchedulerChanged += (_, _) => schedulerChanges++;
        IRenderedComponent<DashboardLayout> layout = context.Render<DashboardLayout>(parameters => parameters
            .Add(x => x.Body, builder => builder.AddMarkupContent(0, "<p>the page</p>")));

        layout.Find("#qz-timezone-select").Change(otherZoneId);

        context.SchedulerState.SelectedTimeZoneId.Should().Be(otherZoneId);
        displayChanges.Should().Be(1,
            "every page formats its timestamps in the selected zone, and none of them re-renders on its own");
        schedulerChanges.Should().Be(0,
            "only the formatting changed: a page told the scheduler changed reads everything again and starts over");
    }

    /// <summary>
    /// A page's timer asks the browser to report its tab, and stops listening when the page goes.
    /// </summary>
    /// <remarks>
    /// A listener left on the document would call into a page that is gone at every tab switch, and there would
    /// be one more for every page visited.
    /// </remarks>
    [Test]
    public async Task LeavingAPageRemovesItsTabListener()
    {
        context.JSInterop.Setup<int>("quartzDashboardVisibility.observe", _ => true).SetResult(7);
        context.Render<AutoRefresh>(parameters => parameters
            .Add(x => x.Every, TimeSpan.FromSeconds(1))
            .Add(x => x.Refresh, () => Task.CompletedTask));

        await context.DisposeComponentsAsync();

        context.JSInterop.VerifyInvoke("quartzDashboardVisibility.unobserve").Arguments.Should().ContainSingle()
            .Which.Should().Be(7, "the listener removed is the one the browser registered for this page");
    }

    /// <summary>
    /// The circuit can end while the browser is asked to stop reporting the tab. The timer is let go of all the same.
    /// </summary>
    [Test]
    public async Task ACircuitThatEndsWhileATimerIsDisposedLeavesNothingOfItBehind()
    {
        context.JSInterop.Setup<int>("quartzDashboardVisibility.observe", _ => true).SetResult(7);
        context.JSInterop.SetupVoid("quartzDashboardVisibility.unobserve", _ => true).SetCanceled();
        context.Render<AutoRefresh>(parameters => parameters
            .Add(x => x.Every, TimeSpan.FromSeconds(1))
            .Add(x => x.Refresh, () => Task.CompletedTask));
        DotNetObjectReference<AutoRefresh> timer = context.Invoked("quartzDashboardVisibility.observe").Should().ContainSingle()
            .Which.Arguments.OfType<DotNetObjectReference<AutoRefresh>>().Should().ContainSingle().Subject;

        await context.DisposeComponentsAsync();

        context.Invoked("quartzDashboardVisibility.unobserve").Should().ContainSingle();
        timer.Invoking(reference => reference.Value).Should().Throw<ObjectDisposedException>();
    }

    [Test]
    public void AnUnknownTimeZoneFallsBackToTheMachinesRatherThanThrowing()
    {
        IRenderedComponent<DashboardLayout> layout = context.Render<DashboardLayout>(parameters => parameters
            .Add(x => x.Body, builder => builder.AddMarkupContent(0, "<p>the page</p>")));

        layout.Find("#qz-timezone-select").Change("Mars/Olympus_Mons");

        context.SchedulerState.SelectedTimeZoneId.Should().Be(TimeZoneInfo.Local.Id,
            "a stale cookie naming a zone this machine does not have must not take the dashboard down");
    }

    [Test]
    public void TheSpinnerSaysWhatItIsDoing()
    {
        IRenderedComponent<LoadingSpinner> spinner = context.Render<LoadingSpinner>();

        spinner.Find(".qz-loading-spinner").GetAttribute("role").Should().Be("status",
            "a spinner a screen reader cannot see is a page that never finishes loading");
        spinner.Markup.Should().Contain("Loading...");
    }

    [Test]
    public void TheFilterDebouncesSoOneReloadFollowsAWordRatherThanEachLetter()
    {
        List<string> filters = [];
        IRenderedComponent<SearchFilter> filter = context.Render<SearchFilter>(parameters => parameters
            .Add(x => x.Debounce, TimeSpan.FromMilliseconds(50))
            .Add(x => x.OnFilterChanged, EventCallback.Factory.Create<string>(this, filters.Add)));

        filter.TypeInto("input", "r");
        filter.TypeInto("input", "re");
        filter.TypeInto("input", "rep");

        filter.WaitForAssertion(() => filters.Should().Equal(["rep"],
            "one query per word typed, not one per keystroke"));
    }

    /// <summary>
    /// A page trims the filter it is given and hands it back. The space before the next word is the reader's.
    /// </summary>
    [Test]
    public void TheFilterKeepsTheSpaceTypedLastWhenItsPageHandsTheTextBackTrimmed()
    {
        IRenderedComponent<SearchFilter> filter = context.Render<SearchFilter>();
        filter.TypeInto("input", "demo ");

        filter.Render(parameters => parameters.Add(x => x.Value, "demo"));
        filter.Find("input").GetAttribute("value").Should().Be("demo ");

        filter.Render(parameters => parameters.Add(x => x.Value, "reports"));
        filter.Find("input").GetAttribute("value").Should().Be("reports", "another text is another filter: Back, or a link");

        filter.Render(parameters => parameters.Add(x => x.Value, null));
        filter.Find("input").GetAttribute("value").Should().BeNullOrEmpty();
    }

    /// <summary>
    /// Every page's title is PageHeader's: the title in an h1 focusable from code alone, which the page is handed, the
    /// page's actions beside it, and a description under it.
    /// </summary>
    [Test]
    public void ThePageHeaderHandsThePageItsHeading()
    {
        ElementReference captured = default;
        IRenderedComponent<PageHeader> header = context.Render<PageHeader>(parameters => parameters
            .Add(x => x.Title, "Schedulers")
            .Add(x => x.Description, "The fleet.")
            .Add(x => x.HeadingCaptured, heading => captured = heading)
            .Add(x => x.Actions, builder => builder.AddMarkupContent(0, "<button type=\"button\">Refresh</button>")));

        IElement h1 = header.Find(".qz-page-header-title > h1");
        h1.TextContent.Should().Be("Schedulers");
        h1.GetAttribute("tabindex").Should().Be("-1", "focusable from code, and not in the Tab order");
        captured.Id.Should().Be(h1.ReferenceOf(), "a dialog gives focus back to the heading when its opener has gone");
        header.Find(".qz-page-header-actions button").TextContent.Should().Be("Refresh");
        header.Find(".qz-page-header-below .qz-page-description").TextContent.Should().Be("The fleet.");
    }

    /// <summary>
    /// The page's title names the browser's tab too, then the product (#4506). Every tab and every history entry read
    /// "Quartz.NET Dashboard", whichever page it was.
    /// </summary>
    [Test]
    public void ThePageHeaderNamesTheTab()
    {
        IRenderedComponent<TestHeadAndBody> document = context.Render<TestHeadAndBody>(parameters => parameters
            .AddChildContent<PageHeader>(header => header.Add(x => x.Title, "Schedulers")));

        Titles(document).Should().Equal(["Schedulers · Quartz.NET"]);
    }

    /// <summary>
    /// A frame with no page in it names the tab after the product alone, and a page that arrives names it after itself:
    /// the frame's title is drawn before the page's, so the page's wins while the page is there.
    /// </summary>
    [Test]
    public void TheFrameNamesTheTabUntilAPageDoes()
    {
        A.CallTo(() => context.Api.GetSchedulers(A<CancellationToken>._)).Returns(new List<SchedulerHeaderDto>
        {
            TestData.Dashboard.SchedulerHeader("acme"),
            TestData.Dashboard.SchedulerHeader("globex")
        });
        A.CallTo(() => context.Api.GetScheduler(A<string>._, A<CancellationToken>._))
            .ReturnsLazily((string name, CancellationToken _) => TestData.Dashboard.SchedulerDetail(SchedulerStatus.Running, name));
        context.WithSchedulerPolicy("acme");
        context.SchedulerState.ActiveSchedulerName = "globex";
        RenderFragment page = builder =>
        {
            builder.OpenComponent<Quartz.Dashboard.Components.Pages.Jobs>(0);
            builder.CloseComponent();
        };

        IRenderedComponent<TestHeadAndBody> document = context.Render<TestHeadAndBody>(parameters => parameters
            .AddChildContent<DashboardLayout>(layout => layout.Add(x => x.Body, page)));

        document.Markup.Should().Contain("Not authorized");
        Titles(document).Should().Equal(["Quartz.NET"], "the visitor may not see the scheduler, so no page is drawn to name the tab");

        document.InvokeAsync(() => context.SchedulerState.ActiveSchedulerName = "acme");

        document.WaitForAssertion(() => Titles(document).Should().Equal(["Jobs · Quartz.NET"],
            "the page arrived after the frame, and its title is the one the tab shows"));
    }

    /// <summary>
    /// The page's title goes with the page, and the frame's comes back.
    /// </summary>
    [Test]
    public void ThePagesTitleGoesWithThePage()
    {
        IRenderedComponent<TestHeadAndBody> document = context.Render<TestHeadAndBody>(parameters => parameters
            .AddChildContent<DashboardLayout>(layout => layout.Add(x => x.Body, builder =>
            {
                builder.OpenComponent<PageHeader>(0);
                builder.AddComponentParameter(1, nameof(PageHeader.Title), "Jobs");
                builder.CloseComponent();
            })));
        Titles(document).Should().Equal(["Jobs · Quartz.NET"]);

        document.Render(parameters => parameters
            .AddChildContent<DashboardLayout>(layout => layout.Add(x => x.Body, builder => builder.AddMarkupContent(0, "<p>loading</p>"))));

        Titles(document).Should().Equal(["Quartz.NET"]);
    }

    /// <summary>
    /// A dashboard inside an application ends every title with the application's name, the frame's too (#4506).
    /// </summary>
    [Test]
    public void TheApplicationsNameEndsTheTabsTitle()
    {
        context.Options.ApplicationName = "Fueling admin";
        IRenderedComponent<TestHeadAndBody> document = context.Render<TestHeadAndBody>(parameters => parameters
            .AddChildContent<DashboardLayout>(layout => layout.Add(x => x.Body, builder =>
            {
                builder.OpenComponent<PageHeader>(0);
                builder.AddComponentParameter(1, nameof(PageHeader.Title), "Jobs");
                builder.CloseComponent();
            })));
        Titles(document).Should().Equal(["Jobs · Quartz.NET · Fueling admin"]);

        document.Render(parameters => parameters
            .AddChildContent<DashboardLayout>(layout => layout.Add(x => x.Body, builder => builder.AddMarkupContent(0, "<p>loading</p>"))));

        Titles(document).Should().Equal(["Quartz.NET · Fueling admin"]);
    }

    private static List<string> Titles(IRenderedComponent<TestHeadAndBody> document)
    {
        return document.FindAll("title").Select(static title => title.TextContent).ToList();
    }

    /// <summary>
    /// The time zone and the theme sit behind a settings button where the header is too narrow for them: a disclosure,
    /// with a name, that Escape and a click beside it close, giving focus back to the button. It is one set of controls
    /// either way, so the stylesheet alone decides whether they are a row or a popover.
    /// </summary>
    [Test]
    public void TheDisplaySettingsAreADisclosureThatEscapeCloses()
    {
        IRenderedComponent<DashboardLayout> layout = context.Render<DashboardLayout>(parameters => parameters
            .Add(x => x.Body, builder => builder.AddMarkupContent(0, "<p>the page</p>")));
        IElement toggle = layout.Find("[data-testid=header-settings-toggle]");
        string reference = toggle.ReferenceOf();

        toggle.GetAttribute("aria-expanded").Should().Be("false");
        toggle.GetAttribute("aria-controls").Should().Be("qz-header-settings-panel");
        toggle.GetAttribute("aria-label").Should().NotBeNullOrEmpty("a button that shows only an icon has a name");
        layout.FindAll("#qz-header-settings-panel select").Select(static select => select.Id).Should().Equal(["qz-timezone-select", "qz-theme-select"]);

        toggle.Click();

        layout.WaitForAssertion(() =>
        {
            layout.Find("[data-testid=header-settings-toggle]").GetAttribute("aria-expanded").Should().Be("true");
            layout.Find("[data-testid=header-settings]").ClassList.Should().Contain("qz-header-settings-open");
        });

        layout.Find("[data-testid=header-settings]").KeyDown(new KeyboardEventArgs { Key = "Escape" });

        layout.WaitForAssertion(() =>
        {
            layout.Find("[data-testid=header-settings-toggle]").GetAttribute("aria-expanded").Should().Be("false");
            context.LastFocused().Should().Be(reference, "focus goes back to the button, never to the page's body");
        });

        layout.Find("[data-testid=header-settings-toggle]").Click();
        layout.WaitForElement("[data-testid=header-settings-backdrop]").Click();

        layout.WaitForAssertion(() =>
        {
            layout.FindAll("[data-testid=header-settings-backdrop]").Should().BeEmpty("a click beside the panel closes it");
            layout.Find("[data-testid=header-settings-toggle]").GetAttribute("aria-expanded").Should().Be("false");
        });
    }

    /// <summary>
    /// The display settings close when focus lands outside them, as Tab past Theme takes it to the page under the panel,
    /// and leave it there: the popover is not modal. The settings stop their own focusin, so moving between the button
    /// and the two selects keeps them open; the browser check holds that part.
    /// </summary>
    [Test]
    public void TheDisplaySettingsCloseWhenFocusLeavesThem()
    {
        IRenderedComponent<DashboardLayout> layout = context.Render<DashboardLayout>(parameters => parameters
            .Add(x => x.Body, builder => builder.AddMarkupContent(0, "<button type=\"button\" id=\"on-the-page\">Refresh</button>")));
        layout.Find("[data-testid=header-settings-toggle]").Click();
        layout.WaitForAssertion(() => layout.Find("[data-testid=header-settings]").ClassList.Should().Contain("qz-header-settings-open"));
        int focusesSoFar = context.Focused().Count;

        layout.Find("#on-the-page").FocusIn();

        layout.WaitForAssertion(() =>
        {
            layout.Find("[data-testid=header-settings]").ClassList.Should().NotContain("qz-header-settings-open");
            layout.Find("[data-testid=header-settings-toggle]").GetAttribute("aria-expanded").Should().Be("false");
        });
        context.Focused().Should().HaveCount(focusesSoFar, "focus stays where the reader took it");
    }
}
