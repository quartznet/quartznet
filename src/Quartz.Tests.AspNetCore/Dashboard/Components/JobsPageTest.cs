using System.Globalization;
using System.Text.RegularExpressions;

using AngleSharp.Dom;

using Bunit;

using FakeItEasy;

using Microsoft.AspNetCore.Components.Web;

using Quartz.Dashboard.Components.Layout;
using Quartz.Dashboard.Components.Pages;
using Quartz.Dashboard.Components.Shared;
using Quartz.Dashboard.Services;
using Quartz.Impl;
using Quartz.Tests.AspNetCore.Dashboard.Support;
using Quartz.Tests.AspNetCore.Support;

namespace Quartz.Tests.AspNetCore.Dashboard.Components;

/// <summary>
/// The Jobs page's paging and group filtering, and what read-only mode takes away.
/// </summary>
public class JobsPageTest
{
    private DashboardComponentContext context = null!;

    [SetUp]
    public void SetUp()
    {
        context = new DashboardComponentContext();
        context.WithScheduler();
        GivenGroups(("reports", false));
    }

    [TearDown]
    public void TearDown()
    {
        context.Dispose();
    }

    [Test]
    public void JobsAreListedUnderTheirGroupWithThatGroupsState()
    {
        GivenJobs(TestData.Dashboard.JobKeys("reports", 2));
        GivenGroups(("reports", true));

        IRenderedComponent<Jobs> page = context.Render<Jobs>();

        page.TextOfAll("h2").Should().Equal(["reports"], "one heading per group, and there is one group");
        page.TextOfAll(".qz-key-badge-value").Should().Equal(["reports.job-1", "reports.job-2"]);
        page.Find(".qz-state-indicator").TextContent.Should().Contain("Paused",
            "a paused group is the first thing to know about it, and only GetJobGroups reports it");
    }

    /// <summary>
    /// The listing is one table, whatever the number of groups (maintainers/dashboard-ui.md): a group is a heading row
    /// that spans it, with the group's state and actions, where a card, a row of buttons and a table head for each
    /// group spent a screen on three jobs. It sits in the shared in-card scroller, so a narrow window scrolls the table
    /// and not the whole content panel: the table keeps 872px below a 1024px window.
    /// </summary>
    [Test]
    public void TheListingIsOneTableWhoseGroupsAreHeadingRows()
    {
        GivenJobs([.. TestData.Dashboard.JobKeys("reports", 2), .. TestData.Dashboard.JobKeys("imports", 1)]);
        GivenGroups(("reports", false), ("imports", true));

        IRenderedComponent<Jobs> page = context.Render<Jobs>();

        page.FindAll("table").Should().ContainSingle("one table and one row of column headings for the whole listing");
        IElement table = page.Find("table.qz-jobs-table");
        table.ParentElement!.ClassList.Should().Contain("qz-table-scroll", "the table's parent is what scrolls");
        page.FindAll(".qz-section").Should().BeEmpty("a group is not a card of its own");
        table.QuerySelectorAll("thead tr").Should().ContainSingle();
        int columns = table.QuerySelectorAll("thead th").Length;

        IHtmlCollection<IElement> groups = table.QuerySelectorAll("tbody[data-testid=job-group]");
        groups.Should().HaveCount(2);
        foreach (IElement group in groups)
        {
            IElement row = group.QuerySelector("tr.qz-group-row")!;
            IElement heading = row.QuerySelector(":scope > th")!;
            heading.GetAttribute("scope").Should().Be("rowgroup", "it is the group's header for a screen reader");
            heading.QuerySelectorAll("h2").Should().ContainSingle();
            heading.QuerySelectorAll("button, input").Should().BeEmpty("a cell of the group is announced with its name and state, not with its buttons' names");
            IElement actions = row.QuerySelector(":scope > td")!;
            actions.QuerySelectorAll(".qz-group-actions button").Select(button => button.TextContent.Trim())
                .Should().Equal("Pause group", "Resume group", "Trigger group");
            Span(row).Should().Be(columns, "the row's cells span every column: one a narrow listing gives up is collapsed, not taken out of the table");
        }

        groups[0].QuerySelectorAll("tr.qz-row-link").Should().HaveCount(2);
        groups[1].QuerySelectorAll("tr.qz-row-link").Should().ContainSingle();
        GroupState(page, "imports").Should().Contain("Paused");
    }

    /// <summary>
    /// A row has one line of actions and says nothing twice: the key is the link to the job, as the row is, with no
    /// "View details" beside it; Trigger now is its one button, and Pause, Resume and Delete are in its menu, none of
    /// them red.
    /// </summary>
    [Test]
    public void ARowHasOneButtonAndAMenuAndItsKeyIsTheLink()
    {
        GivenJobs(TestData.Dashboard.JobKeys("reports", 2));

        IRenderedComponent<Jobs> page = context.Render<Jobs>();

        page.TextOfAll("thead th").Should().NotContain("Details");
        page.Markup.Should().NotContain("View details");
        page.ControlsInsideLinks().Should().BeEmpty("the key's copy button stands beside its link");
        foreach (IElement row in page.FindAll("tr.qz-row-link"))
        {
            row.QuerySelector("td.qz-col-key a")!.GetAttribute("href").Should().Contain("jobs/reports/job-");
            row.QuerySelector("td.qz-col-key .qz-key-badge-copy").Should().NotBeNull("the key can still be copied");
            IElement actions = row.QuerySelector("td.qz-col-actions .qz-actions")!;
            actions.Children.Where(child => child.TagName == "BUTTON").Select(button => button.TextContent.Trim())
                .Should().Equal(["Trigger now"], "the action used most is the row's one button");
            actions.QuerySelectorAll(".qz-button-primary").Should().ContainSingle();
            actions.QuerySelectorAll(".qz-button-danger, .qz-button-danger-outline").Should().BeEmpty("red is the confirming button's");
            actions.QuerySelectorAll(".qz-menu-popover .qz-menu-item").Select(item => item.TextContent.Trim())
                .Should().Equal("Pause", "Resume", "Delete");
            actions.QuerySelector("button.qz-menu-button")!.GetAttribute("aria-label").Should().StartWith("More actions for reports.job-");
        }
    }

    [Test]
    public void ThePagerAsksForTheSliceThePageNumberNames()
    {
        GivenJobs(TestData.Dashboard.JobKeys("reports", 60));

        IRenderedComponent<Jobs> page = context.Render<Jobs>();

        page.TextOfAll(".qz-key-badge-value").Should().HaveCount(25, "the page size is 25");

        page.FindAll(".qz-pagination button").First(button => button.TextContent.Trim() == "2").Click();

        A.CallTo(() => context.Api.QueryJobs(
                TestData.SchedulerName,
                A<DashboardJobQuery>.That.Matches(query => query.Skip == 25 && query.Take == 25),
                A<CancellationToken>._))
            .MustHaveHappened();
        page.TextOfAll(".qz-key-badge-value").Should().Contain("reports.job-26",
            "the second page starts where the first left off");
    }

    [Test]
    public void APageBeyondTheEndIsClampedToTheLastOne()
    {
        GivenJobs(TestData.Dashboard.JobKeys("reports", 30));
        IRenderedComponent<Jobs> page = context.Render<Jobs>();
        page.FindAll(".qz-pagination button").First(button => button.TextContent.Trim() == "2").Click();

        // The listing shrinks under the reader — someone deleted the jobs the second page was showing.
        GivenJobs(TestData.Dashboard.JobKeys("reports", 3));
        page.FindAll("button").First(button => button.TextContent.Trim() == "Pause").Click();
        page.ConfirmPause();

        page.TextOfAll(".qz-key-badge-value").Should().Equal(["reports.job-1", "reports.job-2", "reports.job-3"],
            "a page past the end shows the last page rather than an empty one that looks like a deleted group");
    }

    /// <summary>
    /// Each filter box is named by its label, the word shown over it. An aria-label of its "contains" hint won over that
    /// label: a screen reader heard two boxes called "contains", and voice control found neither by "Group" or "Name".
    /// </summary>
    [TestCase("job-filter-group", "Group")]
    [TestCase("job-filter-name", "Name")]
    public void EachFilterBoxIsNamedByItsLabel(string id, string label)
    {
        GivenJobs(TestData.Dashboard.JobKeys("reports", 1));
        GivenGroups(("reports", false));

        IRenderedComponent<Jobs> page = context.Render<Jobs>();

        page.Find("#" + id).HasAttribute("aria-label").Should().BeFalse("an aria-label would win over the label that names the box");
        page.Find($"label[for={id}]").TextContent.Trim().Should().Be(label);
    }

    [Test]
    public void AGroupFilterNarrowsTheListing()
    {
        GivenJobs([.. TestData.Dashboard.JobKeys("reports", 2), .. TestData.Dashboard.JobKeys("imports", 2)]);
        GivenGroups(("reports", false), ("imports", false));
        IRenderedComponent<Jobs> page = context.Render<Jobs>();
        page.TextOfAll("h2").Should().HaveCount(2);

        page.Find("input.qz-search-filter").Input("imp");

        // The filter is debounced, so the listing reloads a moment after the last keystroke.
        page.WaitForAssertion(() => page.TextOfAll("h2").Should().Equal(["imports"]));
        A.CallTo(() => context.Api.QueryJobs(
                TestData.SchedulerName,
                A<DashboardJobQuery>.That.Matches(query => query.GroupContains == "imp" && query.Skip == 0),
                A<CancellationToken>._))
            .MustHaveHappened();
    }

    [Test]
    public void ANameFilterNarrowsTheListingAndIsWrittenToTheAddress()
    {
        GivenJobs(TestData.Dashboard.JobKeys("reports", 12));
        IRenderedComponent<Jobs> page = context.Render<Jobs>();

        page.Find("#job-filter-name").Input("job-1");

        page.WaitForAssertion(() => A.CallTo(() => context.Api.QueryJobs(
                TestData.SchedulerName,
                A<DashboardJobQuery>.That.Matches(query => query.NameContains == "job-1" && query.Skip == 0),
                A<CancellationToken>._))
            .MustHaveHappened());
        page.WaitForAssertion(() => page.TextOfAll(".qz-key-badge-value").Should().Equal(
            ["reports.job-1", "reports.job-10", "reports.job-11", "reports.job-12"]));
        context.CurrentUri.Should().EndWith("/quartz/jobs?name=job-1",
            "a narrowed listing is a link someone can send or bookmark");
    }

    [Test]
    public void AFilteredAddressOpensTheJobListingNarrowedWithTheFieldsFilledIn()
    {
        GivenJobs([.. TestData.Dashboard.JobKeys("reports", 2), .. TestData.Dashboard.JobKeys("imports", 2)]);
        GivenGroups(("reports", false), ("imports", false));
        context.Navigate("/quartz/jobs?group=imp&name=job-2");

        IRenderedComponent<Jobs> page = context.Render<Jobs>();

        page.TextOfAll(".qz-key-badge-value").Should().Equal(["imports.job-2"]);
        page.Find("#job-filter-group").GetAttribute("value").Should().Be("imp");
        page.Find("#job-filter-name").GetAttribute("value").Should().Be("job-2");
        page.Find("#job-filter-group").Input("");

        page.WaitForAssertion(() => page.TextOfAll(".qz-key-badge-value").Should().Equal(["reports.job-2", "imports.job-2"]));
        context.CurrentUri.Should().EndWith("/quartz/jobs?name=job-2");
    }

    /// <summary>
    /// The address of a filter comes back one round trip after the page wrote it. The reader has typed on by then: the
    /// older address took the box and the listing back to the older filter, and the letters typed since were lost.
    /// </summary>
    [Test]
    public async Task TheAddressOfAnOlderFilterThatComesBackLateDoesNotUndoTheNewerOne()
    {
        context.Dispose();
        context = DashboardComponentContext.OnALateBrowser("/quartz/jobs", out LateNavigationManager browser);
        GivenGroups(("reports", false));
        GivenJobs(TestData.Dashboard.JobKeys("reports", 12));
        IRenderedComponent<Jobs> page = context.Render<Jobs>();

        page.TypeInto("#job-filter-name", "job-1");
        page.WaitForAssertion(() => browser.Navigations.Should().ContainSingle());
        page.TypeInto("#job-filter-name", "job-12");
        page.WaitForAssertion(() => browser.Navigations.Should().HaveCount(2));

        await page.InvokeAsync(browser.Answer);
        ShouldShow("job-12", "reports.job-12");

        await page.InvokeAsync(browser.Answer);
        ShouldShow("job-12", "reports.job-12");
        browser.Uri.Should().EndWith("/quartz/jobs?name=job-12");
        A.CallTo(() => context.Api.QueryJobs(A<string>._, A<DashboardJobQuery>.That.Matches(query => query.NameContains == "job-1"), A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();

        await page.InvokeAsync(() => browser.Visit("http://localhost/quartz/jobs?name=job-3"));
        ShouldShow("job-3", "reports.job-3");

        void ShouldShow(string filter, string job) => page.WaitForAssertion(() =>
        {
            page.Find("#job-filter-name").GetAttribute("value").Should().Be(filter);
            page.TextOfAll(".qz-key-badge-value").Should().Equal([job]);
        });
    }

    [Test]
    public void ReadOnlyModeHidesEveryMutatingAction()
    {
        context.Options.ReadOnly = true;
        GivenJobs(TestData.Dashboard.JobKeys("reports", 2));

        IRenderedComponent<Jobs> page = context.Render<Jobs>();

        page.HasButton("Pause").Should().BeFalse();
        page.HasButton("Trigger now").Should().BeFalse();
        page.HasButton("Delete").Should().BeFalse();
        page.HasButton("Pause group").Should().BeFalse();
        page.TextOfAll("th").Should().NotContain("Actions",
            "the column would be an empty one, which reads as a rendering fault rather than as a policy");
        page.FindAll("td.qz-col-key a[href]").Should().HaveCount(2,
            "a read-only dashboard still navigates");
        page.FindAll(".qz-menu-button").Should().BeEmpty("a menu with nothing in it would be a button that does nothing");
    }

    /// <summary>
    /// <em>Pause group</em> pauses the group in one call rather than a call per job, so the group's header,
    /// which reads the group's own pause, then says Paused (#4319).
    /// </summary>
    [Test]
    public void PauseGroupPausesTheGroupInOneCallAndItsHeaderThenReadsPaused()
    {
        GivenJobs([.. TestData.Dashboard.JobKeys("reports", 2), .. TestData.Dashboard.JobKeys("reports-archive", 3)]);
        bool paused = false;
        A.CallTo(() => context.Api.QueryJobGroups(A<string>._, A<DashboardGroupQuery>._, A<CancellationToken>._))
            .ReturnsLazily(() => TestData.Dashboard.Page<JobGroupDto>([new JobGroupDto("reports", paused), new JobGroupDto("reports-archive", false)]));
        A.CallTo(() => context.Api.PauseJobGroupWith(A<string>._, A<string>._, A<PauseDetails?>._, A<CancellationToken>._))
            .Invokes(() => paused = true);
        IRenderedComponent<Jobs> page = context.Render<Jobs>();
        GroupState(page, "reports").Should().Be("Normal");

        page.FindAll("button").First(button => button.TextContent.Trim() == "Pause group").Click();
        page.ConfirmPause();

        page.WaitForAssertion(() => GroupState(page, "reports").Should().Be("Paused",
            "the header reads the group's own pause, which only a pause of the group writes"));
        A.CallTo(() => context.Api.PauseJobGroupWith(A<string>._, A<string>._, A<PauseDetails?>._, A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
        A.CallTo(() => context.Api.PauseJobGroupWith(TestData.SchedulerName, "reports", A<PauseDetails?>._, A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
        A.CallTo(() => context.Api.PauseJobWith(A<string>._, A<JobKeyDto>._, A<PauseDetails?>._, A<CancellationToken>._))
            .MustNotHaveHappened();
        context.Toasts.Messages.Should().ContainSingle().Which.Message.Should().Be("Paused job group reports.");
        context.ActionLog.GetLatest(10).Should().ContainSingle("one click is one entry")
            .Which.Should().BeEquivalentTo(
                new { Action = "PausedJobGroup", Target = "reports", Succeeded = true, Message = (string?) null },
                options => options.ExcludingMissingMembers());
    }

    /// <summary>
    /// <em>Resume group</em> resumes the group in one call, which lifts a group pause however it was made,
    /// so a group paused through the scheduler's own API then reads Normal (#4319).
    /// </summary>
    [Test]
    public void ResumeGroupResumesTheGroupInOneCallAndItsHeaderThenReadsNormal()
    {
        GivenJobs(TestData.Dashboard.JobKeys("reports", 2));
        bool paused = true;
        A.CallTo(() => context.Api.QueryJobGroups(A<string>._, A<DashboardGroupQuery>._, A<CancellationToken>._))
            .ReturnsLazily(() => TestData.Dashboard.Page<JobGroupDto>([new JobGroupDto("reports", paused)]));
        A.CallTo(() => context.Api.ResumeJobGroup(A<string>._, A<string>._, A<CancellationToken>._))
            .Invokes(() => paused = false);
        IRenderedComponent<Jobs> page = context.Render<Jobs>();
        GroupState(page, "reports").Should().Be("Paused");

        page.FindAll("button").First(button => button.TextContent.Trim() == "Resume group").Click();

        page.WaitForAssertion(() => GroupState(page, "reports").Should().Be("Normal",
            "resuming every job leaves a pause recorded on the group in place; resuming the group lifts it"));
        A.CallTo(() => context.Api.ResumeJobGroup(TestData.SchedulerName, "reports", A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
        A.CallTo(() => context.Api.ResumeJob(A<string>._, A<JobKeyDto>._, A<CancellationToken>._))
            .MustNotHaveHappened();
        context.Toasts.Messages.Should().ContainSingle().Which.Message.Should().Be("Resumed job group reports.");
        context.ActionLog.GetLatest(10).Should().ContainSingle()
            .Which.Should().BeEquivalentTo(new { Action = "ResumedJobGroup", Target = "reports" }, options => options.ExcludingMissingMembers());
    }

    /// <summary>
    /// <em>Trigger group</em> stays a loop, a scheduler having no group-level trigger: it fires each job of the
    /// group it names, not of the groups that merely contain the name, and says how many in one entry.
    /// </summary>
    [Test]
    public void TriggerGroupFiresEachJobOfTheGroupItNamesAndNotOfTheOnesThatMerelyContainIt()
    {
        GivenJobs([.. TestData.Dashboard.JobKeys("reports", 2), .. TestData.Dashboard.JobKeys("reports-archive", 3)]);
        GivenGroups(("reports", false), ("reports-archive", false));
        IRenderedComponent<Jobs> page = context.Render<Jobs>();

        page.FindAll("button").First(button => button.TextContent.Trim() == "Trigger group").Click();

        page.WaitForAssertion(() => context.Toasts.Messages.Should().ContainSingle()
            .Which.Message.Should().Be("Triggered 2 job(s) in group reports."));
        A.CallTo(() => context.Api.TriggerJob(TestData.SchedulerName, A<JobKeyDto>.That.Matches(key => key.Group == "reports"), A<JobDataMap?>._, A<CancellationToken>._))
            .MustHaveHappenedTwiceExactly();
        A.CallTo(() => context.Api.TriggerJob(A<string>._, A<JobKeyDto>.That.Matches(key => key.Group == "reports-archive"), A<JobDataMap?>._, A<CancellationToken>._))
            .MustNotHaveHappened();
        context.ActionLog.GetLatest(10).Should().ContainSingle()
            .Which.Should().BeEquivalentTo(
                new { Action = "TriggeredJobGroup", Target = "reports", Message = "2 job(s)" },
                options => options.ExcludingMissingMembers());
    }

    [Test]
    public void DeletingAJobAsksFirstAndRecordsTheAction()
    {
        GivenJobs(TestData.Dashboard.JobKeys("reports", 1));
        A.CallTo(() => context.Api.DeleteJob(A<string>._, A<JobKeyDto>._, A<CancellationToken>._)).Returns(true);
        IRenderedComponent<Jobs> page = context.Render<Jobs>();

        page.FindAll("button").First(button => button.TextContent.Trim() == "Delete").Click();
        page.Markup.Should().Contain("Delete reports.job-1? This cannot be undone.");
        A.CallTo(() => context.Api.DeleteJob(A<string>._, A<JobKeyDto>._, A<CancellationToken>._)).MustNotHaveHappened();

        page.WaitForElement(".qz-confirm-dialog button.qz-button-danger").Click();

        A.CallTo(() => context.Api.DeleteJob(
                TestData.SchedulerName,
                new JobKeyDto("reports", "job-1"),
                A<CancellationToken>._))
            .MustHaveHappened();
        context.ActionLog.GetLatest(1).Should().ContainSingle()
            .Which.Target.Should().Be("reports.job-1");
        context.Toasts.Messages.Should().ContainSingle()
            .Which.Message.Should().Be("Deleted job reports.job-1.");
    }

    /// <summary>
    /// The confirm dialog closes as soon as it is confirmed, before the call returns, so a second click on
    /// Confirm sends nothing.
    /// </summary>
    /// <remarks>
    /// It stayed open with Confirm live until the call returned, so a second click deleted again and logged a
    /// second entry. The second click is sent as the dialog's own confirmation: over a slow connection, a
    /// double click's second event reaches the page before the browser has drawn the dialog closed.
    /// </remarks>
    [Test]
    public async Task ASecondConfirmSendsNothing()
    {
        GivenJobs(TestData.Dashboard.JobKeys("reports", 1));
        TaskCompletionSource<bool> deleting = new(TaskCreationOptions.RunContinuationsAsynchronously);
        A.CallTo(() => context.Api.DeleteJob(A<string>._, A<JobKeyDto>._, A<CancellationToken>._))
            .Returns(new ValueTask<bool>(deleting.Task));
        IRenderedComponent<Jobs> page = context.Render<Jobs>();

        Button(page, "Delete").Click();
        page.WaitForElement(".qz-confirm-dialog button.qz-button-danger").Click();
        Task secondClick = page.InvokeAsync(() => page.FindComponent<ConfirmDialog>().Instance.OnConfirm.InvokeAsync());

        page.WaitForAssertion(() =>
        {
            A.CallTo(() => context.Api.DeleteJob(A<string>._, A<JobKeyDto>._, A<CancellationToken>._))
                .MustHaveHappenedOnceExactly();
            page.FindAll(".qz-confirm-dialog").Should().BeEmpty("the dialog closes as soon as it is confirmed, while the call is out");
        });

        deleting.SetResult(true);
        await secondClick;

        page.WaitForAssertion(() => context.ActionLog.GetLatest(10).Should().ContainSingle(
            "one delete was sent, so one is recorded"));
    }

    /// <summary>
    /// <em>Trigger now</em> and <em>Trigger group</em> are disabled while their request is out, so a double
    /// click fires the job, or every job in the group, once.
    /// </summary>
    [TestCase("Trigger now")]
    [TestCase("Trigger group")]
    public void ATriggerButtonIsDisabledWhileItsRequestIsOut(string label)
    {
        GivenJobs(TestData.Dashboard.JobKeys("reports", 1));
        TaskCompletionSource triggering = new(TaskCreationOptions.RunContinuationsAsynchronously);
        A.CallTo(() => context.Api.TriggerJob(A<string>._, A<JobKeyDto>._, A<JobDataMap?>._, A<CancellationToken>._))
            .Returns(new ValueTask(triggering.Task));
        IRenderedComponent<Jobs> page = context.Render<Jobs>();

        Button(page, label).Click();

        page.WaitForAssertion(() => Button(page, label).HasAttribute("disabled").Should().BeTrue(
            "its request is still out, and a second click would fire again"));

        triggering.SetResult();

        page.WaitForAssertion(() => Button(page, label).HasAttribute("disabled").Should().BeFalse("the request has answered"));
        A.CallTo(() => context.Api.TriggerJob(A<string>._, A<JobKeyDto>._, A<JobDataMap?>._, A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
    }

    [Test]
    public void DeletingAJobThatIsAlreadyGoneSaysSoRatherThanClaimingItDeletedOne()
    {
        GivenJobs(TestData.Dashboard.JobKeys("reports", 1));
        A.CallTo(() => context.Api.DeleteJob(A<string>._, A<JobKeyDto>._, A<CancellationToken>._)).Returns(false);
        IRenderedComponent<Jobs> page = context.Render<Jobs>();

        page.FindAll("button").First(button => button.TextContent.Trim() == "Delete").Click();
        page.WaitForElement(".qz-confirm-dialog button.qz-button-danger").Click();

        context.Toasts.Messages.Should().ContainSingle()
            .Which.Message.Should().Be("Job reports.job-1 was not deleted - it no longer exists.",
                "the scheduler says whether it found the job, and a listing that is one refresh out of "
                + "date is exactly when it matters");
        context.ActionLog.GetLatest(1).Should().ContainSingle()
            .Which.Succeeded.Should().BeFalse();
    }

    [Test]
    public void AnApiThatRefusesIsReportedInsteadOfLeavingAStaleListing()
    {
        A.CallTo(() => context.Api.QueryJobs(A<string>._, A<DashboardJobQuery>._, A<CancellationToken>._))
            .Throws(new InvalidOperationException("the scheduler is not answering"));

        IRenderedComponent<Jobs> page = context.Render<Jobs>();

        page.Markup.Should().Contain("the scheduler is not answering",
            "the reader can act on what went wrong; an empty listing looks like a scheduler with no jobs");
        page.HasButton("Retry").Should().BeTrue();
    }

    /// <summary>
    /// A read that fails once the listing has been read keeps it, marked stale beside the time it was read,
    /// rather than putting the error in its place.
    /// </summary>
    [Test]
    public void AFailedReloadKeepsTheListingAndMarksItStale()
    {
        GivenJobs(TestData.Dashboard.JobKeys("reports", 2));
        A.CallTo(() => context.Api.ResumeJob(A<string>._, A<JobKeyDto>._, A<CancellationToken>._)).Returns(true);
        IRenderedComponent<Jobs> page = context.Render<Jobs>();

        // The resume answers; the read of the listing after it does not.
        A.CallTo(() => context.Api.QueryJobs(A<string>._, A<DashboardJobQuery>._, A<CancellationToken>._))
            .Throws(new InvalidOperationException("the store is not answering"));
        page.FindAll("button").First(button => button.TextContent.Trim() == "Resume").Click();

        page.WaitForAssertion(() =>
        {
            context.Toasts.Messages.Should().ContainSingle()
                .Which.Message.Should().Be("Resumed job reports.job-1.");
            page.TextOfAll(".qz-key-badge-value").Should().Equal(["reports.job-1", "reports.job-2"],
                "the listing stays until a new one arrives");
            page.FindAll(".qz-error-alert").Should().BeEmpty("a page with a listing to show is not a page that failed to load");
            page.Find("[data-testid=stale-marker]").GetAttribute("title").Should().Be(
                "The last refresh failed: the store is not answering");
        });
    }

    /// <summary>
    /// The Refresh button reads the listing again, and the header's status with it. Nothing reads on a timer.
    /// </summary>
    /// <remarks>
    /// The page read once and never again, so a job added by a deployment, or a scheduler put in standby from
    /// another tab, stayed out of sight until the browser was reloaded.
    /// </remarks>
    [Test]
    public async Task TheRefreshButtonReadsTheListingAndTheHeaderStatusAgain()
    {
        GivenJobs(TestData.Dashboard.JobKeys("reports", 1));
        IRenderedComponent<DashboardLayout> layout = context.Render<DashboardLayout>(parameters => parameters
            .Add(x => x.Body, builder =>
            {
                builder.OpenComponent<Jobs>(0);
                builder.CloseComponent();
            }));
        layout.WaitForAssertion(() => layout.TextOfAll(".qz-key-badge-value").Should().Equal(["reports.job-1"]));

        GivenJobs(TestData.Dashboard.JobKeys("reports", 2));
        context.WithScheduler(status: SchedulerStatus.Standby);
        context.Clock.Advance(TimeSpan.FromMinutes(5));

        // A tick the clock made due is queued on the renderer before this, so it has run once this has.
        await layout.InvokeAsync(() => { });
        layout.TextOfAll(".qz-key-badge-value").Should().Equal(["reports.job-1"], "the page reads nothing on a timer");

        layout.Find("[data-testid=refresh]").Click();

        layout.WaitForAssertion(() =>
        {
            layout.TextOfAll(".qz-key-badge-value").Should().Equal(["reports.job-1", "reports.job-2"],
                "the button reads the listing again");
            layout.Find(".qz-scheduler-status .qz-state-dot").ClassList.Should().Contain("qz-state-standby",
                "the header's status is read with the page");
        });
    }

    /// <summary>
    /// A read-only HTTP API's refusal reaches the reader as a message rather than as a mutation that
    /// silently did nothing.
    /// </summary>
    /// <remarks>
    /// A server with <c>QuartzHttpApiOptions.ReadOnly</c> set answers a mutating route with <c>403</c>
    /// and problem details, which <c>HttpScheduler</c> surfaces as an
    /// <see cref="HttpClientException" /> carrying the detail. The dashboard's own <c>ReadOnly</c> hides
    /// the buttons; the API's binds a dashboard that has no idea it is fronting a read-only server, so
    /// what it says has to survive the trip to the toast.
    /// </remarks>
    [Test]
    public void ARefusalFromAReadOnlyApiIsShownToTheReader()
    {
        GivenJobs(TestData.Dashboard.JobKeys("reports", 1));
        A.CallTo(() => context.Api.DeleteJob(A<string>._, A<JobKeyDto>._, A<CancellationToken>._))
            .Throws(new HttpClientException(
                "Received response with status code Forbidden, error details: The Quartz HTTP API is configured as read-only."));

        IRenderedComponent<Jobs> page = context.Render<Jobs>();

        page.FindAll("button").First(button => button.TextContent.Trim() == "Delete").Click();
        page.WaitForElement(".qz-confirm-dialog button.qz-button-danger").Click();

        context.Toasts.Messages.Should().ContainSingle()
            .Which.Message.Should().Contain("read-only",
                "the server said why it refused, and a dashboard that swallowed it would leave the reader clicking");
        context.ActionLog.GetLatest(1).Should().ContainSingle()
            .Which.Succeeded.Should().BeFalse();
    }

    /// <summary>
    /// A failed action leaves the page it was taken from as it was: the toast and the Action Log say why.
    /// </summary>
    /// <remarks>
    /// The listing was read and is still true; only the pause failed. Replacing it with the error and its
    /// Retry button took away the page the reader was acting on, to repeat what the toast already said.
    /// </remarks>
    [Test]
    public void AFailedPauseLeavesTheListingAndRaisesAToast()
    {
        GivenJobs(TestData.Dashboard.JobKeys("reports", 2));
        A.CallTo(() => context.Api.PauseJob(A<string>._, A<JobKeyDto>._, A<CancellationToken>._))
            .Throws(new InvalidOperationException("the store is not answering"));

        IRenderedComponent<Jobs> page = context.Render<Jobs>();

        page.FindAll("button").First(button => button.TextContent.Trim() == "Pause").Click();
        page.ConfirmPause();

        page.WaitForAssertion(() =>
        {
            context.Toasts.Messages.Should().ContainSingle()
                .Which.Message.Should().Be("the store is not answering");
            page.TextOfAll(".qz-key-badge-value").Should().Equal(["reports.job-1", "reports.job-2"],
                "the listing was read and is still true; only the pause failed");
            page.FindAll(".qz-error-alert").Should().BeEmpty("the toast is the report, not an error in place of the page");
        });
    }

    /// <summary>
    /// The same trip for the agent's refusal: a worker whose <c>DashboardAgentOptions.ReadOnly</c> is set
    /// answers <c>403</c> with the agent's own words, and the dashboard — which has no idea the agent is
    /// read-only, since its own <c>ReadOnly</c> is off and the buttons are there — shows them.
    /// </summary>
    [Test]
    public void ARefusalFromAReadOnlyAgentIsShownToTheReader()
    {
        GivenJobs(TestData.Dashboard.JobKeys("reports", 1));
        A.CallTo(() => context.Api.PauseJob(A<string>._, A<JobKeyDto>._, A<CancellationToken>._))
            .Throws(new HttpClientException("Received response with status code Forbidden, error details: " + AgentCarrier.ReadOnlyDetail));

        IRenderedComponent<Jobs> page = context.Render<Jobs>();

        page.FindAll("button").First(button => button.TextContent.Trim() == "Pause").Click();
        page.ConfirmPause();

        context.Toasts.Messages.Should().ContainSingle()
            .Which.Message.Should().Contain("dashboard agent is configured as read-only",
                "the worker decided, and what it said has to reach the reader who clicked");
        context.ActionLog.GetLatest(1).Should().ContainSingle()
            .Which.Succeeded.Should().BeFalse();
    }

    /// <summary>
    /// The group labels are read a page at a time, so a scheduler with more groups than one page holds
    /// still has every one of its listed jobs labelled.
    /// </summary>
    /// <remarks>
    /// It used to ask for every group in one call with <c>Take = int.MaxValue</c>. Over HTTP that
    /// travels as <c>take=all</c>, which a server with <c>QuartzHttpApiOptions.MaxPageSize</c> set
    /// answers with that many rows and a <c>hasMore</c> — and <c>HttpScheduler</c> refuses to hand a
    /// truncated page back as everything, so the page threw rather than labelling anything.
    /// </remarks>
    [Test]
    public void TheGroupLabelsAreReadAPageAtATime()
    {
        List<JobGroupDto> groups = [];
        for (int index = 0; index < PagedQuery.DefaultTake + 3; index++)
        {
            groups.Add(new JobGroupDto("group" + index.ToString("D4", CultureInfo.InvariantCulture), index == PagedQuery.DefaultTake + 2));
        }

        A.CallTo(() => context.Api.QueryJobGroups(A<string>._, A<DashboardGroupQuery>._, A<CancellationToken>._))
            .ReturnsLazily((string _, DashboardGroupQuery query, CancellationToken _) =>
            {
                query.Take.Should().Be(PagedQuery.DefaultTake, "a page is asked for by its size, never with an unbounded take");
                return TestData.Dashboard.Page<JobGroupDto>(
                    groups.Skip(query.Skip).Take(query.Take).ToList(),
                    groups.Count);
            });

        string lastGroup = groups[^1].Name;
        GivenJobs([new JobKeyDto(lastGroup, "nightly")]);

        IRenderedComponent<Jobs> page = context.Render<Jobs>();

        page.Markup.Should().Contain("Paused",
            "the job on screen belongs to the last group of the last page, and its state is what the label says");
    }

    [Test]
    public void EachJobShowsItsLastRunLastSuccessAndHowLongItHasBeenFailing()
    {
        GivenJobs(TestData.Dashboard.JobKeys("reports", 3));
        DateTimeOffset lastRun = new(2030, 1, 1, 12, 0, 0, TimeSpan.Zero);
        A.CallTo(() => context.Api.GetJobRunStatuses(A<string>._, A<IReadOnlyCollection<JobKeyDto>>._, A<CancellationToken>._))
            .Returns(new List<JobRunStatus>
            {
                new(TestData.SchedulerName, new JobKey("job-1", "reports"), lastRun, JobRunResult.Succeeded) { LastSucceededAtUtc = lastRun },
                new(TestData.SchedulerName, new JobKey("job-2", "reports"), lastRun, JobRunResult.Failed)
                {
                    LastSucceededAtUtc = lastRun.AddDays(-1),
                    ConsecutiveFailures = 3,
                    LastFailureMessage = "the upstream system is down"
                }
            });

        IRenderedComponent<Jobs> page = context.Render<Jobs>();

        page.TextOfAll("th").Should().ContainInOrder(["Last run", "Last success", "Failing"]);
        page.TextOfAll(".qz-job-last-run .qz-state-label").Should().Equal(["Succeeded", "Failed"]);
        page.TextOfAll(".qz-job-last-success").Should().Equal(["2030-01-01 12:00:00 +00:00", "2029-12-31 12:00:00 +00:00", "—"],
            "a job with no recorded run has a dash, not an invented time");
        IElement failing = page.Find(".qz-failing-badge");
        failing.TextContent.Should().Be("failing ×3");
        failing.GetAttribute("href").Should().EndWith("history?outcome=failed&jobGroup=reports&jobName=job-2&result=failed",
            "the badge opens the History page on that job's failures that gave up");
        failing.GetAttribute("aria-label").Should().Be("failing ×3: the last 3 runs of reports.job-2 failed. Open them in History",
            "the link's name starts with what it shows, then says whose runs and where it goes");

        A.CallTo(() => context.Api.GetJobRunStatuses(
                TestData.SchedulerName,
                A<IReadOnlyCollection<JobKeyDto>>.That.Matches(keys => keys.Count == 3),
                A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
    }

    [Test]
    public void TheStatusesAreReadOnceForThePageInView()
    {
        GivenJobs(TestData.Dashboard.JobKeys("reports", 60));
        A.CallTo(() => context.Api.GetJobRunStatuses(A<string>._, A<IReadOnlyCollection<JobKeyDto>>._, A<CancellationToken>._))
            .Returns(new List<JobRunStatus>());

        context.Render<Jobs>();

        // One call for the page's jobs: not one per job, and not one for every job.
        A.CallTo(() => context.Api.GetJobRunStatuses(A<string>._, A<IReadOnlyCollection<JobKeyDto>>._, A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
        A.CallTo(() => context.Api.GetJobRunStatuses(
                A<string>._,
                A<IReadOnlyCollection<JobKeyDto>>.That.Matches(keys => keys.Count == 25),
                A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
    }

    [Test]
    public void EachJobShowsItsWindowAndAChipWhenLateOrInError()
    {
        GivenJobs(TestData.Dashboard.JobKeys("reports", 3));

        // Health is judged from the same history the run statuses are read from, so a source that answers one answers
        // both; the chip sits under the failing badge.
        DateTimeOffset failedAt = new(2030, 1, 1, 12, 0, 0, TimeSpan.Zero);
        A.CallTo(() => context.Api.GetJobRunStatuses(A<string>._, A<IReadOnlyCollection<JobKeyDto>>._, A<CancellationToken>._))
            .Returns(new List<JobRunStatus>
            {
                new(TestData.SchedulerName, new JobKey("job-1", "reports"), failedAt, JobRunResult.Failed) { ConsecutiveFailures = 8 }
            });
        A.CallTo(() => context.Api.GetJobHealth(A<string>._, A<JobHealthQuery>._, A<CancellationToken>._))
            .Returns(new List<JobHealth>
            {
                new()
                {
                    Job = new JobKey("job-1", "reports"),
                    Status = Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Unhealthy,
                    Reasons =
                    [
                        new JobHealthReason { Kind = JobHealthReasonKind.NoSuccessWithin, Status = Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Unhealthy, SucceededWithin = new TimeSpan(1, 2, 0, 0) },
                        new JobHealthReason { Kind = JobHealthReasonKind.TriggerInError, Status = Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Degraded, Trigger = new TriggerKey("nightly", "reports") }
                    ],
                    Requirement = new JobSuccessRequirement(new TimeSpan(1, 2, 0, 0), Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Unhealthy)
                },
                new()
                {
                    Job = new JobKey("job-2", "reports"),
                    Status = Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Healthy,
                    Reasons = [],
                    Requirement = new JobSuccessRequirement(TimeSpan.FromHours(1), Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Degraded)
                },
                new() { Job = new JobKey("job-3", "reports"), Status = Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Healthy, Reasons = [] }
            });

        IRenderedComponent<Jobs> page = context.Render<Jobs>();

        page.TextOfAll("th").Should().Contain("Succeeds within");
        page.TextOfAll(".qz-job-succeeds-within").Select(Words).Should().Equal(["26 h", "1 h", "—"],
            "a window reads as the dashboard's durations do, and a job held to no window has a dash");
        page.Find(".qz-job-succeeds-within span").GetAttribute("title").Should().Be("1.02:00:00; Unhealthy when late",
            "the exact window, as configuration spells it, is the title");
        IElement chip = page.Find("[data-testid=job-health-chip]");
        chip.TextContent.Trim().Should().Be("Unhealthy");
        Words(chip.GetAttribute("title")!).Should().Be("no success in 26 h; trigger in ERROR: reports.nightly");
        IElement stack = page.Find(".qz-job-failing .qz-job-failing-stack");
        stack.Children.Select(child => child.ClassList.Contains("qz-failing-badge") ? "badge" : child.ClassList.Contains("qz-job-health-chip") ? "chip" : "?")
            .Should().Equal(["badge", "chip"], "the badge and the chip stack in one column, the badge first");
        page.FindAll("[data-testid=job-health-chip]").Should().HaveCount(1, "a healthy job wears no chip");

        A.CallTo(() => context.Api.GetJobHealth(
                TestData.SchedulerName,
                A<JobHealthQuery>.That.Matches(query => query.IncludeHealthy && query.Jobs != null && query.Jobs.Count == 3),
                A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
    }

    /// <summary>
    /// The Failing cell holds the failing badge and, for a job late or in error, the status chip. Side by side they were
    /// wider than the column, which a fixed-layout table does not grow, and the chip ran over Succeeds within. bUnit has no
    /// layout, so the stack and the column's width are held here by arithmetic on the stylesheet, and measured in a
    /// browser.
    /// </summary>
    [Test]
    public void TheFailingBadgeAndTheChipStackInAColumnWideEnoughForEither()
    {
        string css = File.ReadAllText(HistoryPageTest.DashboardStylesheet());

        Regex.Match(css, @"(?m)^\.qz-job-failing-stack \{([^}]*)\}").Groups[1].Value.Should()
            .Contain("display: flex;").And.Contain("flex-direction: column;", "one under the other, never side by side");

        string failing = Regex.Match(css, @"(?m)^\.qz-jobs-table th\.qz-col-failing,\s*\.qz-jobs-table td\.qz-col-failing \{([^}]*)\}").Groups[1].Value;
        int width = int.Parse(Regex.Match(failing, @"width: (\d+)px;").Groups[1].Value, CultureInfo.InvariantCulture);
        (width - 2 * 8).Should().BeGreaterThanOrEqualTo(96,
            "inside its 8px paddings the column holds a three-digit badge, failing ×123, about 92px with its border, and the 60px chip");

        string window = Regex.Match(css, @"(?m)^\.qz-jobs-table th\.qz-col-succeeds-within,\s*\.qz-jobs-table td\.qz-col-succeeds-within \{([^}]*)\}").Groups[1].Value;
        window.Should().MatchRegex(@"width: \d+px;", "the window column has a width of its own, not the last run's 168px");

        // Every heading keeps one line (.qz-table thead th is nowrap), and SUCCEEDS WITHIN on one line, about 105px in the
        // headings' tracked capitals, is wider than the 96px column and ran into ACTIONS. Its two words wrap, as the
        // Agenda's Execution group heading does, each narrower than the column inside its paddings.
        Regex.Match(css, @"(?m)^\.qz-table-header th,\s*\.qz-table thead th \{([^}]*)\}").Groups[1].Value.Should()
            .Contain("white-space: nowrap;", "the shared rule this heading has to override");
        Regex.Match(css, @"(?m)^\.qz-jobs-table th\.qz-col-succeeds-within \{([^}]*)\}").Groups[1].Value.Should()
            .Contain("white-space: normal;", "the heading wraps between its words rather than running into the next column");
    }

    /// <summary>
    /// The table is laid out fixed, so the key gets what the other columns leave. The columns give way by the width of the
    /// listing: by the window's, a listing beside an open sidebar, the dashboard's or an application's, had no names.
    /// </summary>
    [Test]
    public void TheKeyKeepsItsWidthHoweverNarrowTheListingIs()
    {
        GivenJobs(TestData.Dashboard.JobKeys("reports", 2));
        string css = File.ReadAllText(HistoryPageTest.DashboardStylesheet());

        context.Render<Jobs>().Find("table.qz-jobs-table").ParentElement!.ClassList.Should().Contain("qz-jobs-listing");
        css.Should().MatchRegex(@"(?m)^\.qz-jobs-listing \{\s*container: qz-jobs-listing / inline-size;");
        css.Should().NotMatchRegex(@"@media [^{]*\{\s*\.qz-jobs-table", "no step follows the window's width");

        Match narrow = Regex.Match(css, @"@container qz-jobs-listing \(max-width: (\d+)px\) \{\s*\.qz-jobs-table \{\s*min-width: (\d+)px;");
        narrow.Success.Should().BeTrue();
        const int Fixed = 168 + 112 + 176; // last run, Failing and actions
        int givesWay = int.Parse(narrow.Groups[1].Value, CultureInfo.InvariantCulture);
        int minimum = int.Parse(narrow.Groups[2].Value, CultureInfo.InvariantCulture);
        (givesWay + 1 - Fixed - 108 - 96).Should().BeGreaterThanOrEqualTo(212, "Last success and Succeeds within give way before the key does");
        (minimum - Fixed).Should().BeGreaterThanOrEqualTo(180, "below that the table scrolls in its card instead");
        minimum.Should().BeLessThanOrEqualTo(654 - 17, "in a 768px window of the dashboard it fits its card, beside a classic scrollbar");
    }

    [Test]
    public void ASourceThatCannotSayLeavesTheWindowColumnOut()
    {
        GivenJobs(TestData.Dashboard.JobKeys("reports", 2));

        IRenderedComponent<Jobs> page = context.Render<Jobs>();

        page.TextOfAll("th").Should().NotContain("Succeeds within", "a source older than 4.10 cannot say which jobs need attention");
        page.FindAll("[data-testid=job-health-chip]").Should().BeEmpty();
    }

    [Test]
    public void ASourceThatKeepsNoStatusLeavesTheColumnsOut()
    {
        GivenJobs(TestData.Dashboard.JobKeys("reports", 2));

        IRenderedComponent<Jobs> page = context.Render<Jobs>();

        page.TextOfAll("th").Should().NotContain(["Last run", "Last success", "Failing"],
            "a column of dashes would say the jobs never ran, which nobody said");
        page.TextOfAll(".qz-key-badge-value").Should().HaveCount(2, "the listing itself is unaffected");
    }

    /// <summary>
    /// Each dialog is handed the control that opened it, which focus goes back to as it closes, and the listing, which
    /// focus goes to instead when that control has left the page by then. For an item of a row's menu that control is
    /// the menu's button: the item is gone with the list by the time the dialog closes. Without the control, focus goes
    /// back to whatever had it as the dialog opened: after a click that moves no focus, as Safari's on a button, that is
    /// the page's heading, and the next Tab would go on from the top of the page.
    /// </summary>
    [TestCase("a row's Pause")]
    [TestCase("a row's Delete")]
    [TestCase("Pause group")]
    public void EachDialogIsHandedTheControlThatOpenedIt(string opener)
    {
        GivenJobs(TestData.Dashboard.JobKeys("reports", 2));
        IRenderedComponent<Jobs> page = context.Render<Jobs>();
        string listing = page.Find("[data-testid=job-results]").ReferenceOf();

        // Read off the control's first render, the only one that carries its reference.
        string control = (opener == "Pause group" ? Opener(page, opener) : RowMenu(page, "reports.job-1")).ReferenceOf();

        Opener(page, opener).Click();

        page.WaitForAssertion(() => context.Invoked("quartzDashboardDialog.open").Should().ContainSingle());
        context.LastDialogOpened().Should().Be(new DashboardComponentContext.DialogFocus(control, listing));
    }

    /// <summary>
    /// A row's Delete closes its dialog before the call, so focus goes back to the row's menu, and the read after it
    /// takes the row away with the menu: focus goes on to the listing rather than fall to the page's body.
    /// </summary>
    [Test]
    public void ConfirmingARowsDeleteMovesFocusToTheListingOnceItsRowHasGone()
    {
        List<JobKeyDto> listed = [.. TestData.Dashboard.JobKeys("reports", 3)];
        GivenJobs(listed);
        TaskCompletionSource<bool> deleted = new();
        A.CallTo(() => context.Api.DeleteJob(TestData.SchedulerName, new JobKeyDto("reports", "job-2"), A<CancellationToken>._))
            .Returns(new ValueTask<bool>(deleted.Task));
        IRenderedComponent<Jobs> page = context.Render<Jobs>();
        string listing = page.Find("[data-testid=job-results]").ReferenceOf();
        RowButton(page, "reports.job-2", "Delete").Click();
        page.WaitForElement(".qz-confirm-dialog button.qz-button-danger").Click();
        page.WaitForAssertion(() => page.FindAll(".qz-confirm-dialog").Should().BeEmpty("the dialog closes before the call, while the row is still listed"));
        int focusedSoFar = context.Focused().Count;

        listed.RemoveAt(1);
        deleted.SetResult(true);

        page.WaitForAssertion(() => page.TextOfAll(".qz-key-badge-value").Should().Equal(["reports.job-1", "reports.job-3"]));
        page.WaitForAssertion(() => context.Focused().Should().HaveCount(focusedSoFar + 1));
        context.LastFocused().Should().Be(listing);
    }

    /// <summary>
    /// The rows are keyed by their job, so a job a Refresh lists above the others gets a row of its own, whose menu its
    /// dialog is handed. Drawn again in place, as Refresh draws a listing it keeps on screen, each row would show the job
    /// listed above the one it was drawn for: the new job's menu would be one recorded for another job, and every
    /// other row's dialog would give focus back to the row above its own.
    /// </summary>
    [Test]
    public void AJobARefreshListsAboveTheOthersHandsItsDialogItsOwnControl()
    {
        List<JobKeyDto> listed = [.. TestData.Dashboard.JobKeys("reports", 2, firstIndex: 2)];
        GivenJobs(listed);
        IRenderedComponent<Jobs> page = context.Render<Jobs>();
        page.WaitForAssertion(() => page.TextOfAll(".qz-key-badge-value").Should().Equal(["reports.job-2", "reports.job-3"]));
        listed.InsertRange(0, TestData.Dashboard.JobKeys("reports", 1));
        page.Find("[data-testid=refresh]").Click();
        page.WaitForAssertion(() => page.TextOfAll(".qz-key-badge-value").Should().Equal(["reports.job-1", "reports.job-2", "reports.job-3"]));

        // Only a row drawn for the new job carries a reference: one drawn again in place does not.
        string newRowsMenu = RowMenu(page, "reports.job-1").ReferenceOf();
        RowButton(page, "reports.job-1", "Delete").Click();

        page.WaitForAssertion(() => context.Invoked("quartzDashboardDialog.open").Should().ContainSingle());
        page.Find(".qz-confirm-dialog p").TextContent.Should().Contain("reports.job-1");
        context.LastDialogOpened().ReturnFocus.Should().Be(newRowsMenu);
    }

    /// <summary>
    /// The read an action starts keeps the page on screen until it answers, as Refresh does: the row's Pause the reader
    /// pressed stays where it was, and nothing else takes focus. Behind the spinner, on a store or a host that answers
    /// after a delay, the page and the control with it would leave the screen while the read is out, and focus would fall
    /// to the page's body as the page shrank.
    /// </summary>
    [Test]
    public void AnActionsReadKeepsTheListingOnScreenUntilItAnswers()
    {
        GivenJobs(TestData.Dashboard.JobKeys("reports", 2));
        IRenderedComponent<Jobs> page = context.Render<Jobs>();
        RowButton(page, "reports.job-1", "Pause").Click();
        TaskCompletionSource<PagedResult<JobKeyDto>> reread = new();
        A.CallTo(() => context.Api.QueryJobs(A<string>._, A<DashboardJobQuery>._, A<CancellationToken>._))
            .Returns(new ValueTask<PagedResult<JobKeyDto>>(reread.Task));
        int focusedSoFar = context.Focused().Count;

        page.WaitForElement(".qz-pause-confirm").Click();

        page.WaitForAssertion(() => A.CallTo(() => context.Api.QueryJobs(A<string>._, A<DashboardJobQuery>._, A<CancellationToken>._))
            .MustHaveHappenedTwiceExactly());
        page.FindAll(".qz-pause-dialog").Should().BeEmpty("the dialog closes as the read goes out");
        page.FindAll(".qz-loading-spinner").Should().BeEmpty("the spinner is for a page with nothing read to show");
        page.TextOfAll(".qz-key-badge-value").Should().Equal(["reports.job-1", "reports.job-2"]);
        RowButton(page, "reports.job-1", "Pause").Should().NotBeNull();
        context.Focused().Should().HaveCount(focusedSoFar, "focus stays on the Pause the dialog gave it back to");

        reread.SetResult(TestData.Dashboard.Page<JobKeyDto>(TestData.Dashboard.JobKeys("reports", 2), 2));

        page.WaitForAssertion(() => page.TextOfAll(".qz-key-badge-value").Should().Equal(["reports.job-1", "reports.job-2"]));
        page.FindAll(".qz-loading-spinner").Should().BeEmpty();
    }

    /// <summary>
    /// The spinner stays for a page with nothing read to show, and for one asked for another listing: the first read,
    /// and the read another page of the pager starts, put it up until they answer, as the jobs on screen are not the
    /// ones asked for.
    /// </summary>
    [Test]
    public void TheFirstReadAndAnotherPagesReadShowTheSpinner()
    {
        TaskCompletionSource<PagedResult<JobKeyDto>> first = new();
        A.CallTo(() => context.Api.QueryJobs(A<string>._, A<DashboardJobQuery>._, A<CancellationToken>._))
            .Returns(new ValueTask<PagedResult<JobKeyDto>>(first.Task));
        IRenderedComponent<Jobs> page = context.Render<Jobs>();

        page.FindAll(".qz-loading-spinner").Should().ContainSingle("there is nothing read to show yet");

        first.SetResult(TestData.Dashboard.Page<JobKeyDto>(TestData.Dashboard.JobKeys("reports", 25), 60));
        page.WaitForAssertion(() => page.TextOfAll(".qz-key-badge-value").Should().HaveCount(25));
        TaskCompletionSource<PagedResult<JobKeyDto>> second = new();
        A.CallTo(() => context.Api.QueryJobs(A<string>._, A<DashboardJobQuery>._, A<CancellationToken>._))
            .Returns(new ValueTask<PagedResult<JobKeyDto>>(second.Task));

        page.FindAll(".qz-pagination button").First(button => button.TextContent.Trim() == "2").Click();

        page.WaitForAssertion(() => page.FindAll(".qz-loading-spinner").Should().ContainSingle("the jobs on screen are not page 2's"));
        second.SetResult(TestData.Dashboard.Page<JobKeyDto>(TestData.Dashboard.JobKeys("reports", 25, firstIndex: 26), 60));
        page.WaitForAssertion(() => page.TextOfAll(".qz-key-badge-value").Should().Contain("reports.job-26"));
    }

    /// <summary>
    /// A read that answers after a newer one is dropped. The pager stays on screen while an action's read is out, so a
    /// reader can move to page 2 before the read a Pause started answers, and that read would write page 1's jobs under a
    /// pager that says page 2.
    /// </summary>
    [Test]
    public async Task AnActionsReadThatAnswersAfterAnotherPagesReadIsDropped()
    {
        GivenJobs(TestData.Dashboard.JobKeys("reports", 30));
        IRenderedComponent<Jobs> page = context.Render<Jobs>();
        page.WaitForAssertion(() => page.TextOfAll(".qz-key-badge-value").Should().HaveCount(25));
        TaskCompletionSource<PagedResult<JobKeyDto>> pausesRead = new();
        A.CallTo(() => context.Api.QueryJobs(A<string>._, A<DashboardJobQuery>._, A<CancellationToken>._))
            .Returns(new ValueTask<PagedResult<JobKeyDto>>(pausesRead.Task)).Once();
        RowButton(page, "reports.job-1", "Pause").Click();

        // The dialog's Confirm is done once the Pause and the read after it are.
        Task paused = page.WaitForElement(".qz-pause-confirm").ClickAsync(new MouseEventArgs());
        page.WaitForAssertion(() => A.CallTo(() => context.Api.QueryJobs(A<string>._, A<DashboardJobQuery>._, A<CancellationToken>._))
            .MustHaveHappenedTwiceExactly());

        page.FindAll(".qz-pagination button").First(button => button.TextContent.Trim() == "2").Click();
        page.WaitForAssertion(() => page.TextOfAll(".qz-key-badge-value").Should().Equal(
            TestData.Dashboard.JobKeys("reports", 5, firstIndex: 26).Select(job => job.Group + "." + job.Name)));

        pausesRead.SetResult(TestData.Dashboard.Page<JobKeyDto>(TestData.Dashboard.JobKeys("reports", 25), 30));
        await paused;

        page.TextOfAll(".qz-key-badge-value").Should().Equal(
            TestData.Dashboard.JobKeys("reports", 5, firstIndex: 26).Select(job => job.Group + "." + job.Name),
            "the page shows the jobs of the page its pager is on");
        page.Find(".qz-pagination [aria-current=page]").TextContent.Trim().Should().Be("2");
    }

    private static IElement Opener(IRenderedComponent<Jobs> page, string opener)
    {
        return opener switch
        {
            "a row's Pause" => RowButton(page, "reports.job-1", "Pause"),
            "a row's Delete" => RowButton(page, "reports.job-1", "Delete"),
            _ => page.FindAll(".qz-group-row .qz-group-actions button").Single(button => button.TextContent.Trim() == "Pause group")
        };
    }

    /// <summary>The button of that label in the row of the job with that key.</summary>
    private static IElement RowButton(IRenderedComponent<Jobs> page, string job, string label)
    {
        return page.FindAll("tr.qz-row-link")
            .Single(row => row.QuerySelector(".qz-key-badge-value")?.TextContent.Trim() == job)
            .QuerySelectorAll("td.qz-col-actions button")
            .First(button => button.TextContent.Trim() == label);
    }

    /// <summary>The button of the menu in the row of the job with that key.</summary>
    private static IElement RowMenu(IRenderedComponent<Jobs> page, string job)
    {
        return page.FindAll("tr.qz-row-link")
            .Single(row => row.QuerySelector(".qz-key-badge-value")?.TextContent.Trim() == job)
            .QuerySelector("td.qz-col-actions button.qz-menu-button")!;
    }

    /// <summary>How many columns a row's cells take between them.</summary>
    private static int Span(IElement row)
    {
        return row.Children.Sum(cell => int.Parse(cell.GetAttribute("colspan") ?? "1", CultureInfo.InvariantCulture));
    }

    private static IElement Button(IRenderedComponent<Jobs> page, string label)
    {
        return page.FindAll("button").First(button => button.TextContent.Trim() == label);
    }

    private void GivenJobs(IReadOnlyList<JobKeyDto> jobs)
    {
        A.CallTo(() => context.Api.QueryJobs(A<string>._, A<DashboardJobQuery>._, A<CancellationToken>._))
            .ReturnsLazily((string _, DashboardJobQuery query, CancellationToken _) =>
            {
                List<JobKeyDto> matched = jobs
                    .Where(job => (query.GroupContains is null
                            || job.Group.Contains(query.GroupContains, StringComparison.OrdinalIgnoreCase))
                        && (query.NameContains is null
                            || job.Name.Contains(query.NameContains, StringComparison.OrdinalIgnoreCase)))
                    .ToList();

                return TestData.Dashboard.Page<JobKeyDto>(
                    matched.Skip(query.Skip).Take(query.Take).ToList(),
                    matched.Count);
            });
    }

    private void GivenGroups(params (string Name, bool Paused)[] groups)
    {
        List<JobGroupDto> dtos = [];
        foreach ((string name, bool paused) in groups)
        {
            dtos.Add(new JobGroupDto(name, paused));
        }

        A.CallTo(() => context.Api.QueryJobGroups(A<string>._, A<DashboardGroupQuery>._, A<CancellationToken>._))
            .Returns(TestData.Dashboard.Page<JobGroupDto>(dtos));
    }

    /// <summary>
    /// The state the header of <paramref name="group" />'s section reads.
    /// </summary>
    private static string? GroupState(IRenderedComponent<Jobs> page, string group)
    {
        return page.FindAll("tbody[data-testid=job-group]")
            .Single(section => section.QuerySelector("h2")?.TextContent.Trim() == group)
            .QuerySelector(".qz-group-heading .qz-state-indicator")?
            .GetAttribute("title");
    }

    /// <summary>A window's words with their no-break spaces read as spaces.</summary>
    private static string Words(string text) => text.Replace(DisplayValueHelper.NoBreakSpace, ' ').Trim();
}
