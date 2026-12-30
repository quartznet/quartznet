using AngleSharp.Dom;

using Bunit;

using FakeItEasy;

using Quartz.Dashboard.Components.Pages;
using Quartz.Dashboard.Services;
using Quartz.Tests.AspNetCore.Support;

namespace Quartz.Tests.AspNetCore.Dashboard.Components;

/// <summary>
/// One execution's own page — outcome, timings, what it threw and what it logged — and the History row
/// that leads to it.
/// </summary>
public class ExecutionDetailPageTest
{
    private const string JobGone =
        "The job DummyGroup.DummyJob is no longer stored. A job that isn't durable is deleted with its last "
        + "trigger; store it with StoreDurably() to run it again.";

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
    public void TheCapturedLogIsShownBesideTheOutcome()
    {
        GivenExecution(Entry() with
        {
            Succeeded = false,
            ExceptionMessage = "the upstream system is down",
            RetryAttempt = 2,
            Log = "2030-01-01T12:00:00.000Z info Reports.Nightly: starting\n2030-01-01T12:00:01.000Z fail Reports.Nightly: gave up"
        });

        IRenderedComponent<ExecutionDetail> page = Render("entry-1");

        page.WaitForAssertion(() =>
        {
            page.Find("[data-testid=execution-log]").TextContent.Should().Be(
                "2030-01-01T12:00:00.000Z info Reports.Nightly: starting\n2030-01-01T12:00:01.000Z fail Reports.Nightly: gave up",
                "the log is shown as the job wrote it, line breaks and all");
            page.Markup.Should().Contain("the upstream system is down");
            page.Markup.Should().Contain("retry 2", "which attempt this was is part of the outcome");
            page.Markup.Should().Contain("DummyGroup.DummyJob");
        });

        A.CallTo(() => context.Api.GetExecution(TestData.SchedulerName, "entry-1", A<CancellationToken>._))
            .MustHaveHappened();
    }

    [Test]
    public void AnExecutionThatLoggedNothingSaysHowToCaptureIt()
    {
        GivenExecution(Entry());

        IRenderedComponent<ExecutionDetail> page = Render("entry-1");

        page.WaitForAssertion(() =>
        {
            page.Find("[data-testid=execution-no-log]").TextContent.Should().Contain("UseExecutionLogCapture()",
                "an empty panel reads as a fault, and the reader needs to know capture is a choice");
            page.Markup.Should().Contain("the regular fire");
            page.FindAll("[data-testid=execution-log]").Should().BeEmpty();
        });
    }

    [Test]
    public void TheRunsResultSummaryMetricsAndOriginAreShown()
    {
        GivenExecution(Entry() with
        {
            Result = JobRunResult.Skipped,
            Summary = "no stale reservations",
            MetricsJson = """{"scanned":1200,"released":0,"window":"00:05:00"}""",
            Manual = true,
            FireInstanceId = "node-a-17",
            DueTimeUtc = TestData.Dashboard.FiredAt.AddSeconds(-12),
            StartDelay = TimeSpan.FromSeconds(12),
            Origin = FiringOrigin.Manual,
            ExceptionType = "System.InvalidOperationException",
            ExceptionMessage = "the upstream system is down"
        });

        IRenderedComponent<ExecutionDetail> page = Render("entry-1");

        page.WaitForAssertion(() =>
        {
            page.Find(".qz-state-label").TextContent.Should().Be("Skipped");
            page.Find("[data-testid=execution-summary]").TextContent.Should().Be("no stale reservations");
            page.FindAll("[data-testid=execution-manual]").Should().BeEmpty(
                "a row that knows its origin says Manual there, and once");
            page.Find("[data-testid=execution-fire-instance]").TextContent.Should().Be("node-a-17",
                "the fire instance id is what finds the run's span and log lines elsewhere");
            page.Find("[data-testid=execution-due-label]").TextContent.Should().Be("Due");
            page.Find("[data-testid=execution-due]").TextContent.Should().Be("2024-05-06 07:07:57 +00:00",
                "the run was due twelve seconds before it fired at 07:08:09 UTC");
            page.Find("[data-testid=execution-start-delay]").TextContent.Should().Be("12 s",
                "the run started twelve seconds after it was due");
            page.Find("[data-testid=execution-origin]").TextContent.Should().StartWith("Manual",
                "the run was asked for, not fired by its schedule");
            page.Find("[data-testid=execution-requested-by]").TextContent.Should().Be("—",
                "a manual run nobody named says so under its origin");
            page.Find("[data-testid=execution-exception]").TextContent.Should().Be(
                "System.InvalidOperationException: the upstream system is down",
                "the exception is its type first, then what it said");
            page.Find("[data-testid=execution-exception-type]").GetAttribute("href").Should().Be(
                "quartz/history?exceptionType=System.InvalidOperationException",
                "the type links to every failure of it, by the full name the filter matches exactly");
            page.FindAll("[data-testid=execution-metrics] tbody tr").Select(row => row.TextContent.Trim()).Should().Equal(
                ["scanned1200", "released0", "window00:05:00"],
                "one row per metric, in the order the job reported them");
        });
    }

    /// <summary>
    /// The stored time is the occurrence the run serves; it is called Due only where the run's lateness is measured
    /// from it too, so Fired minus Due is about Started late by wherever the page says Due.
    /// </summary>
    [TestCase("scheduled", FiringOrigin.Schedule, 0, 3, 3, "Due")]
    [TestCase("backfill", FiringOrigin.Backfill, 0, 7200, 4, "Slot")]
    [TestCase("retry", FiringOrigin.Schedule, 1, 302, 2, "Occurrence")]
    [TestCase("catch-up", FiringOrigin.Schedule, 0, 602, 2, "Occurrence")]
    [TestCase("plain recovery", FiringOrigin.Schedule, 0, 602, 602, "Due")]
    public void TheStoredTimeIsCalledDueOnlyWhereLatenessIsMeasuredFromIt(
        string run, FiringOrigin origin, int retryAttempt, int firedSecondsAfter, int lateSeconds, string label)
    {
        GivenExecution(Entry() with
        {
            DueTimeUtc = TestData.Dashboard.FiredAt.AddSeconds(-firedSecondsAfter),
            StartDelay = TimeSpan.FromSeconds(lateSeconds),
            Origin = origin,
            RetryAttempt = retryAttempt
        });

        IRenderedComponent<ExecutionDetail> page = Render("entry-1");

        page.WaitForAssertion(() =>
        {
            page.Find("[data-testid=execution-due-label]").TextContent.Should().Be(label, run);
            if (label == "Due")
            {
                page.FindAll("[data-testid=execution-due-note]").Should().BeEmpty("{0}: Due needs no note", run);
                Math.Abs(firedSecondsAfter - lateSeconds).Should().BeLessThanOrEqualTo(1, "the premise: fired minus due is about late");
            }
            else
            {
                page.Find("[data-testid=execution-due-note]").TextContent.Should().Contain(
                    label == "Slot" ? "the slot it filled" : "this attempt was due later", run);
            }
        });
    }

    /// <summary>
    /// A row with a due time and no delay says nothing about when its attempt was due, so a run that fired two minutes
    /// after it is a late run, called Due, not one served by a later attempt.
    /// </summary>
    [Test]
    public void ARowWithNoDelayCallsItsTimeDue()
    {
        GivenExecution(Entry() with
        {
            DueTimeUtc = TestData.Dashboard.FiredAt.AddMinutes(-2),
            StartDelay = null,
            Origin = FiringOrigin.Schedule
        });

        IRenderedComponent<ExecutionDetail> page = Render("entry-1");

        page.WaitForAssertion(() =>
        {
            page.Find("[data-testid=execution-due-label]").TextContent.Should().Be("Due",
                "read as no delay, the two minutes would have said a later attempt was due");
            page.FindAll("[data-testid=execution-due-note]").Should().BeEmpty();
            page.Find("[data-testid=execution-start-delay]").TextContent.Should().Be("—", "and the delay says it was not measured");
        });
    }

    /// <summary>
    /// A backfill runs its slot under a trigger of its own, so the page links to the trigger it stands in for, read
    /// from the slot's key: a row written before 4.9, with no origin, says it too.
    /// </summary>
    [Test]
    public void ABackfilledSlotLinksToTheTriggerItWasBackfilledFor()
    {
        GivenExecution(Entry() with { TriggerGroup = "backfill:nightly", TriggerName = "at-midnight@2026-09-01T00:00:00Z" });

        IRenderedComponent<ExecutionDetail> page = Render("entry-1");

        page.WaitForAssertion(() =>
        {
            IElement link = page.Find("[data-testid=execution-backfill-of]");
            link.TextContent.Should().Be("nightly.at-midnight");
            link.GetAttribute("href").Should().EndWith("triggers/nightly/at-midnight");
        });
    }

    /// <summary>
    /// A manual or backfill run says who asked for it under its origin; a scheduled one has no such row (#4504).
    /// </summary>
    [TestCase(FiringOrigin.Manual, "alice@example.com", "alice@example.com")]
    [TestCase(FiringOrigin.Backfill, "ops", "ops")]
    [TestCase(FiringOrigin.Schedule, null, null)]
    public void ARunSaysWhoAskedForIt(FiringOrigin origin, string? requestedBy, string? shown)
    {
        GivenExecution(Entry() with { Origin = origin, Manual = origin == FiringOrigin.Manual, RequestedBy = requestedBy });

        IRenderedComponent<ExecutionDetail> page = Render("entry-1");

        page.WaitForAssertion(() =>
        {
            page.Find("[data-testid=execution-origin]");
            if (shown is null)
            {
                page.FindAll("[data-testid=execution-requested-by]").Should().BeEmpty("nobody asks for a scheduled run");
            }
            else
            {
                page.Find("[data-testid=execution-requested-by]").TextContent.Should().Be(shown);
            }
        });
    }

    /// <summary>
    /// A requester, a summary, an exception or a metric with no break point wraps inside its cell rather than widening
    /// the page: both of the run page's value tables carry the class whose cells wrap anywhere (#4504).
    /// </summary>
    [Test]
    public void ALongValueSitsInATableWhoseCellsWrap()
    {
        string unbroken = new('a', TriggerJobOptions.MaxRequestedByLength);
        GivenExecution(Entry() with
        {
            Origin = FiringOrigin.Manual,
            Manual = true,
            RequestedBy = unbroken,
            Summary = unbroken,
            MetricsJson = $$"""{"note":"{{unbroken}}"}"""
        });

        IRenderedComponent<ExecutionDetail> page = Render("entry-1");

        page.WaitForAssertion(() =>
        {
            page.Find("[data-testid=execution-requested-by]").TextContent.Should().Be(unbroken);
            page.Find("[data-testid=execution-requested-by]").Closest("table")!.ClassList.Should().Contain("qz-execution-table");
            page.Find("[data-testid=execution-summary]").Closest("table")!.ClassList.Should().Contain("qz-execution-table");
            page.Find("[data-testid=execution-metrics]").ClassList.Should().Contain("qz-execution-table");
        });
    }

    [Test]
    public void ARunOfATriggersOwnHasNoBackfillLink()
    {
        GivenExecution(Entry() with { TriggerGroup = "nightly", TriggerName = "at-midnight@noon" });

        IRenderedComponent<ExecutionDetail> page = Render("entry-1");

        page.WaitForAssertion(() => page.Find("[data-testid=execution-origin]"));
        page.FindAll("[data-testid=execution-backfill-of]").Should().BeEmpty(
            "an @ in a trigger's own name is no slot: only a backfill's group starts backfill:");
    }

    [Test]
    public void ARunFromBeforeTheHistoryGrewSaysWhatItDoesNotKnow()
    {
        GivenExecution(Entry());

        IRenderedComponent<ExecutionDetail> page = Render("entry-1");

        page.WaitForAssertion(() =>
        {
            page.Find("[data-testid=execution-due]").TextContent.Should().Be("—",
                "a row written before 4.9 carries no due time");
            page.Find("[data-testid=execution-start-delay]").TextContent.Should().Be("—",
                "and no delay was measured for it");
            page.Find("[data-testid=execution-origin]").TextContent.Should().Be("—",
                "and no origin was recorded for it");
            page.Find("[data-testid=execution-exception]").TextContent.Should().Be("—",
                "and nothing failed in it");
        });
    }

    /// <summary>
    /// A run over items lists them, failed first as the row keeps them, under one count line, and its Result row says
    /// how many failed (#4520).
    /// </summary>
    [Test]
    public void ARunsItemsAreListedUnderTheirCountLineAndTheResultSaysHowManyFailed()
    {
        List<JobRunItem> items = [JobRunItem.Failed("acme", "timed out"), JobRunItem.Skipped("initech", "no invoices")];
        items.AddRange(Enumerable.Range(1, 18).Select(i => JobRunItem.Succeeded("tenant-" + i)));
        GivenExecution(Entry() with
        {
            Succeeded = false,
            Result = JobRunResult.Failed,
            Summary = "1 of 20 items failed: acme.",
            Items = items,
            ItemCount = 20,
            FailedItemCount = 1
        });

        IRenderedComponent<ExecutionDetail> page = Render("entry-1");

        page.WaitForAssertion(() =>
        {
            Words(page.Find("[data-testid=execution-result]").TextContent).Should().Be("Failed 1 of 20 items failed",
                "the Result row says how many items failed beside the run's own result, as History's badges sit beside theirs");
            page.Find("[data-testid=execution-failed-items]").ClassList.Should().Contain("qz-item-chip-danger",
                "on a failed run the count wears the failure's colour");
            page.Find("[data-testid=execution-item-count]").TextContent.Should().Be("20 items: 18 succeeded, 1 skipped, 1 failed");
            page.FindAll("[data-testid=execution-items-partial]").Should().BeEmpty("every item is listed");

            List<IElement> rows = [.. page.FindAll("[data-testid=execution-items] tbody tr")];
            rows.Should().HaveCount(20);
            rows[0].Children[0].TextContent.Should().Be("acme", "the failed item is first, as the row keeps it");
            rows[0].Children[1].TextContent.Trim().Should().Be("Failed");
            rows[0].Children[2].TextContent.Should().Be("timed out");
            rows[2].Children[2].TextContent.Should().Be("—", "an item with no message says so");
        });
    }

    [Test]
    public void APartialListOfItemsSaysHowManyFit()
    {
        GivenExecution(Entry() with
        {
            Succeeded = false,
            Result = JobRunResult.Failed,
            Items = [JobRunItem.Failed("a"), JobRunItem.Failed("b"), JobRunItem.Failed("c"), JobRunItem.Succeeded("d")],
            ItemCount = 2000,
            FailedItemCount = 3
        });

        IRenderedComponent<ExecutionDetail> page = Render("entry-1");

        page.WaitForAssertion(() =>
        {
            page.Find("[data-testid=execution-item-count]").TextContent.Should().Be("2,000 items: 3 failed",
                "with only some items at hand, the line says what the row counted whole");
            page.Find("[data-testid=execution-items-partial]").TextContent.Should().Be(
                "Showing 4 of 2,000 items; every failed item is listed first.");
            page.FindAll("[data-testid=execution-items] tbody tr").Should().HaveCount(4);
        });
    }

    /// <summary>
    /// A run of hundreds of items keeps its list in a box that scrolls, as the captured log does, with the count line
    /// and the note over it, so Metrics and the log stay within reach; and the list's columns are the same from run to
    /// run.
    /// </summary>
    [Test]
    public void TheItemsListScrollsInABoxOfItsOwnUnderItsCountLineAndNote()
    {
        GivenExecution(Entry() with
        {
            Succeeded = false,
            Result = JobRunResult.Failed,
            Items = [JobRunItem.Failed("a"), .. Enumerable.Range(0, 463).Select(i => JobRunItem.Succeeded("tenant-" + i))],
            ItemCount = 2000,
            FailedItemCount = 1
        });

        IRenderedComponent<ExecutionDetail> page = Render("entry-1");

        page.WaitForAssertion(() =>
        {
            IElement box = page.Find("[data-testid=execution-items-scroll]");
            box.ClassList.Should().Contain("qz-items-scroll", "the box is bounded and scrolls, as the captured log is");
            box.GetAttribute("tabindex").Should().Be("0", "a keyboard reaches the list to scroll it");
            box.QuerySelector("[data-testid=execution-items]").Should().NotBeNull("the table is what scrolls");
            box.QuerySelectorAll("tbody tr").Should().HaveCount(464);

            IElement countLine = page.Find("[data-testid=execution-item-count]");
            IElement note = page.Find("[data-testid=execution-items-partial]");
            box.Contains(countLine).Should().BeFalse("the count line stays over the list");
            box.Contains(note).Should().BeFalse("and so does the note");
            countLine.ClassList.Should().Contain("qz-items-summary", "it sits under its heading as Metrics' text does under its own");
            note.TextContent.Should().Be("Showing 464 of 2,000 items; every failed item is listed first.");
            List<IElement> order = [.. page.FindAll("[data-testid=execution-item-count], [data-testid=execution-items-partial], [data-testid=execution-items-scroll]")];
            order.Select(x => x.GetAttribute("data-testid")).Should().Equal(
                ["execution-item-count", "execution-items-partial", "execution-items-scroll"]);

            page.FindAll("[data-testid=execution-items] thead th").Select(th => th.ClassName ?? "").Should().Equal(
                ["qz-items-col-key", "qz-items-col-result", ""], "the key and the result have widths of their own");
            page.Find("[data-testid=execution-no-metrics]").Should().NotBeNull("Metrics follows the list");
        });
    }

    [Test]
    public void ASucceededRunWithFailedItemsWearsTheWarningChip()
    {
        GivenExecution(Entry() with
        {
            Result = JobRunResult.Succeeded,
            Items = [JobRunItem.Failed("acme"), JobRunItem.Succeeded("globex")],
            ItemCount = 2,
            FailedItemCount = 1
        });

        IRenderedComponent<ExecutionDetail> page = Render("entry-1");

        page.WaitForAssertion(() =>
        {
            Words(page.Find("[data-testid=execution-result]").TextContent).Should().Be("Succeeded 1 of 2 items failed");
            page.Find("[data-testid=execution-failed-items]").ClassList.Should().Contain("qz-item-chip-warning",
                "a run the job counted a success still had an item fail, which is not a clean run");
        });
    }

    [Test]
    public void ARunWithoutItemsHasNoItemsSection()
    {
        GivenExecution(Entry() with { Result = JobRunResult.Succeeded });

        IRenderedComponent<ExecutionDetail> page = Render("entry-1");

        page.WaitForAssertion(() =>
        {
            page.Find("[data-testid=execution-no-metrics]").Should().NotBeNull("the Metrics section is as it was");
            page.FindAll("[data-testid=execution-item-count]").Should().BeEmpty(
                "most jobs never report items, so a run without them gets no section and no hint");
            page.FindAll("[data-testid=execution-items]").Should().BeEmpty();
            page.FindAll("[data-testid=execution-failed-items]").Should().BeEmpty();
            page.FindAll("h2").Select(h => h.TextContent).Should().NotContain("Items");
        });
    }

    [Test]
    public void ARunThatReportedNoMetricsSaysHowAJobReportsThem()
    {
        GivenExecution(Entry());

        IRenderedComponent<ExecutionDetail> page = Render("entry-1");

        page.WaitForAssertion(() =>
        {
            page.Find("[data-testid=execution-no-metrics]").TextContent.Should().Contain("JobRunReport");
            page.Find("[data-testid=execution-manual]").TextContent.Should().StartWith("No");
            page.Find(".qz-state-label").TextContent.Should().Be("Succeeded", "a row written before 4.4 answers through its success");
        });
    }

    /// <summary>
    /// A failure whose input the history recorded shows it, and Run again says it carries it and does.
    /// </summary>
    [Test]
    public void ARecordedInputIsShownAndRunAgainCarriesIt()
    {
        const string input = "{\"invoiceId\":42,\"note\":\"café\"}";
        GivenExecution(Entry() with { Succeeded = false, ExceptionMessage = "the mail server refused", Input = input });

        IRenderedComponent<ExecutionDetail> page = Render("entry-1");

        page.WaitForAssertion(() =>
        {
            page.Find("[data-testid=execution-input]").TextContent.Should().Be(input, "the input is shown as the scheduler stored it");
            page.Find("[data-testid=execution-input-state]").TextContent.Should().Be("Recorded, 31 bytes",
                "the size is in UTF-8 bytes, which is what the cap counts");
            page.Find("[data-testid=execution-run-again]").TextContent.Should().Be("Run again with the original input");
        });

        page.Find("[data-testid=execution-run-again]").Click();

        page.WaitForAssertion(() => A.CallTo(() => context.Api.TriggerJob(
                TestData.SchedulerName,
                A<JobKeyDto>.That.Matches(key => key.Group == "DummyGroup" && key.Name == "DummyJob"),
                A<JobDataMap?>.That.Matches(data => data != null && data.GetString(SchedulerConstants.JobInput) == input),
                A<CancellationToken>._))
            .MustHaveHappenedOnceExactly());

        context.ActionLog.GetLatest().Should().ContainSingle().Which.Action.Should().Be("TriggerJobWithData");
        context.Toasts.Messages.Should().ContainSingle()
            .Which.Message.Should().Be("Triggered job DummyGroup.DummyJob with the original input.");
    }

    /// <summary>
    /// The input is shown with its masked properties hidden (#4321); Run again sends it as it was recorded.
    /// </summary>
    [Test]
    public void AMaskedPropertyOfTheInputIsHiddenAndRunAgainSendsIt()
    {
        context.Options.MaskedJobDataKeys.Add("password");
        const string input = "{\"user\":\"a\",\"password\":\"hunter2\"}";
        GivenExecution(Entry() with { Succeeded = false, ExceptionMessage = "the mail server refused", Input = input });

        IRenderedComponent<ExecutionDetail> page = Render("entry-1");

        page.WaitForAssertion(() => page.Find("[data-testid=execution-input]").TextContent.Should().Be("{\"user\":\"a\",\"password\":\"••••••\"}"));
        page.Markup.Should().NotContain("hunter2");

        page.Find("[data-testid=execution-run-again]").Click();

        page.WaitForAssertion(() => A.CallTo(() => context.Api.TriggerJob(
                TestData.SchedulerName,
                A<JobKeyDto>._,
                A<JobDataMap?>.That.Matches(data => data != null && data.GetString(SchedulerConstants.JobInput) == input),
                A<CancellationToken>._))
            .MustHaveHappenedOnceExactly());
    }

    /// <summary>
    /// A failure with no recorded input says how to record one, and Run again says it carries none.
    /// </summary>
    [Test]
    public void AFailureWithoutARecordedInputRunsAgainWithoutOne()
    {
        GivenExecution(Entry() with { Succeeded = false, ExceptionMessage = "the mail server refused" });

        IRenderedComponent<ExecutionDetail> page = Render("entry-1");

        page.WaitForAssertion(() =>
        {
            page.Find("[data-testid=execution-input-state]").TextContent.Should().Contain("RecordInput",
                "a reader who expected an input needs to know recording one is a choice");
            page.FindAll("[data-testid=execution-input]").Should().BeEmpty();
            page.Find("[data-testid=execution-run-again]").TextContent.Should().Be("Run again without input");
        });

        page.Find("[data-testid=execution-run-again]").Click();

        page.WaitForAssertion(() => A.CallTo(() => context.Api.TriggerJob(
                TestData.SchedulerName, A<JobKeyDto>._, null, A<CancellationToken>._))
            .MustHaveHappenedOnceExactly());

        context.ActionLog.GetLatest().Should().ContainSingle().Which.Action.Should().Be("TriggerJob");
    }

    [Test]
    public void ARunAgainTheSchedulerRefusesIsLoggedAsFailed()
    {
        GivenExecution(Entry() with { Succeeded = false, Input = "{}" });
        A.CallTo(() => context.Api.TriggerJob(A<string>._, A<JobKeyDto>._, A<JobDataMap?>._, A<CancellationToken>._))
            .Throws(new SchedulerException("the job no longer exists"));

        IRenderedComponent<ExecutionDetail> page = Render("entry-1");
        page.WaitForAssertion(() => page.Find("[data-testid=execution-run-again]"));
        page.Find("[data-testid=execution-run-again]").Click();

        page.WaitForAssertion(() => context.Toasts.Messages.Should().ContainSingle()
            .Which.Message.Should().Be("the job no longer exists"));
        context.ActionLog.GetLatest().Should().ContainSingle()
            .Which.Should().Match<DashboardActionLogEntry>(entry => entry.Action == "TriggerJobWithData" && !entry.Succeeded,
                "a refused mutation is recorded as one, under the name of what was asked for");
    }

    /// <summary>
    /// The page shows one run, so it asks once whether the run's job is still stored. A job that was not
    /// durable is gone with its last trigger: the button is disabled, and its title says why and what to do.
    /// </summary>
    [Test]
    public void AJobNoLongerStoredDisablesRunAgainAndSaysWhy()
    {
        GivenExecution(Entry() with { Succeeded = false, ExceptionMessage = "the mail server refused" });
        A.CallTo(() => context.Api.GetJobDetail(TestData.SchedulerName, A<JobKeyDto>._, A<CancellationToken>._))
            .Throws(new KeyNotFoundException("Job 'DummyGroup.DummyJob' was not found in scheduler 'TestScheduler'."));

        IRenderedComponent<ExecutionDetail> page = Render("entry-1");

        page.WaitForAssertion(() =>
        {
            IElement button = page.Find("[data-testid=execution-run-again]");
            button.HasAttribute("disabled").Should().BeTrue("there is no job left to fire");
            button.GetAttribute("title").Should().Be(JobGone);
        });

        A.CallTo(() => context.Api.GetJobDetail(
                TestData.SchedulerName,
                A<JobKeyDto>.That.Matches(key => key.Group == "DummyGroup" && key.Name == "DummyJob"),
                A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
    }

    /// <summary>
    /// A job deleted after the page was loaded is found out when Run again fails: the toast says the job is
    /// gone, the button is disabled from then on, and the action log keeps the scheduler's own answer.
    /// </summary>
    [Test]
    public void ARunAgainWhoseJobWentSinceThePageLoadedSaysSo()
    {
        const string refusal = "The job (DummyGroup.DummyJob) referenced by the trigger does not exist.";
        GivenExecution(Entry() with { Succeeded = false });
        A.CallTo(() => context.Api.GetJobDetail(A<string>._, A<JobKeyDto>._, A<CancellationToken>._))
            .Returns(new ValueTask<JobDetailDto>(StoredJob())).Once()
            .Then.Throws(new KeyNotFoundException("Job 'DummyGroup.DummyJob' was not found in scheduler 'TestScheduler'."));
        A.CallTo(() => context.Api.TriggerJob(A<string>._, A<JobKeyDto>._, A<JobDataMap?>._, A<CancellationToken>._))
            .Throws(new JobPersistenceException(refusal));

        IRenderedComponent<ExecutionDetail> page = Render("entry-1");
        page.WaitForAssertion(() => page.Find("[data-testid=execution-run-again]").HasAttribute("disabled").Should().BeFalse(
            "the job was there when the page was loaded"));
        page.Find("[data-testid=execution-run-again]").Click();

        page.WaitForAssertion(() =>
        {
            context.Toasts.Messages.Should().ContainSingle().Which.Message.Should().Be(JobGone);
            page.Find("[data-testid=execution-run-again]").HasAttribute("disabled").Should().BeTrue(
                "pressing it again would fail the same way");
        });
        context.ActionLog.GetLatest().Should().ContainSingle()
            .Which.Should().Match<DashboardActionLogEntry>(
                entry => entry.Action == "TriggerJob" && !entry.Succeeded && entry.Message == refusal,
                "the action log keeps what the scheduler answered");
    }

    [Test]
    public void AnInputTooLargeToRecordIsSaidToBe()
    {
        GivenExecution(Entry() with { Succeeded = false, InputTooLarge = true });

        IRenderedComponent<ExecutionDetail> page = Render("entry-1");

        page.WaitForAssertion(() =>
        {
            page.Find("[data-testid=execution-input-state]").TextContent.Should().Contain("MaxInputBytes");
            page.Find("[data-testid=execution-run-again]").TextContent.Should().Be("Run again without input");
        });
    }

    [Test]
    public void ASuccessOrARunBeingRetriedOffersNoRunAgain()
    {
        GivenExecution(Entry() with { Input = "{}" });
        IRenderedComponent<ExecutionDetail> success = Render("entry-1");
        success.WaitForAssertion(() => success.Find("[data-testid=execution-input]").TextContent.Should().Be("{}"));
        success.FindAll("[data-testid=execution-run-again]").Should().BeEmpty("a success has nothing to run again");

        GivenExecution(Entry() with { Succeeded = false, RetryScheduled = true });
        IRenderedComponent<ExecutionDetail> retrying = Render("entry-1");
        retrying.WaitForAssertion(() => retrying.Find("[data-testid=execution-input-state]"));
        retrying.FindAll("[data-testid=execution-run-again]").Should().BeEmpty(
            "the trigger already has another attempt coming, and a button here would add a second one");
    }

    /// <summary>
    /// Triggering a job with job data is Administer, so an operator is not offered Run again of a run that
    /// carried input, and is told why in its place. Running it without the input is not offered instead: the
    /// job would do something other than what the failed run was asked to do.
    /// </summary>
    [Test]
    public void AnOperatorIsToldThatRunningARunWithInputAgainNeedsAdminister()
    {
        context.WithOperatorRole(SchedulerAccess.Operate);
        GivenExecution(Entry() with { Succeeded = false, ExceptionMessage = "the mail server refused", Input = "{\"invoiceId\":42}" });

        IRenderedComponent<ExecutionDetail> page = Render("entry-1");

        page.WaitForAssertion(() => page.Find("[data-testid=execution-run-again-withheld]").TextContent.Should().Be(
            "Running it again with its input needs Administer."));
        page.FindAll("[data-testid=execution-run-again]").Should().BeEmpty(
            "neither with the input, which the scheduler would refuse, nor without it, which would change what the job does");
        page.Find("[data-testid=execution-input]").TextContent.Should().Be("{\"invoiceId\":42}", "reading the input is View");
    }

    /// <summary>
    /// A run that carried no input, or one whose input was too large to keep, is run again without input at
    /// Operate, as it always was, and says nothing of Administer.
    /// </summary>
    [TestCase(false)]
    [TestCase(true)]
    public void AnOperatorRunsAgainARunWithoutInput(bool inputTooLarge)
    {
        context.WithOperatorRole(SchedulerAccess.Operate);
        GivenExecution(Entry() with { Succeeded = false, InputTooLarge = inputTooLarge });

        IRenderedComponent<ExecutionDetail> page = Render("entry-1");

        page.WaitForAssertion(() => page.Find("[data-testid=execution-run-again]").TextContent.Should().Be("Run again without input"));
        page.FindAll("[data-testid=execution-run-again-withheld]").Should().BeEmpty();

        page.Find("[data-testid=execution-run-again]").Click();

        page.WaitForAssertion(() => A.CallTo(() => context.Api.TriggerJob(
                TestData.SchedulerName, A<JobKeyDto>._, null, A<CancellationToken>._))
            .MustHaveHappenedOnceExactly());
        context.ActionLog.GetLatest().Should().ContainSingle()
            .Which.Should().Match<DashboardActionLogEntry>(entry => entry.Action == "TriggerJob" && entry.Succeeded);
    }

    /// <summary>
    /// An administrator, and a dashboard with no operation policy, run a run with input again with its input.
    /// </summary>
    /// <param name="role">The visitor's role, or <see langword="null" /> for a dashboard with no operation policy.</param>
    [TestCase(SchedulerAccess.Administer)]
    [TestCase(null)]
    public void RunAgainCarriesTheInputForAnAdministratorOrWithoutARolePolicy(SchedulerAccess? role)
    {
        const string input = "{\"invoiceId\":42}";
        if (role is { } access)
        {
            context.WithOperatorRole(access);
        }

        GivenExecution(Entry() with { Succeeded = false, Input = input });

        IRenderedComponent<ExecutionDetail> page = Render("entry-1");

        page.WaitForAssertion(() => page.Find("[data-testid=execution-run-again]").TextContent.Should().Be("Run again with the original input"));
        page.FindAll("[data-testid=execution-run-again-withheld]").Should().BeEmpty();

        page.Find("[data-testid=execution-run-again]").Click();

        page.WaitForAssertion(() => A.CallTo(() => context.Api.TriggerJob(
                TestData.SchedulerName,
                A<JobKeyDto>._,
                A<JobDataMap?>.That.Matches(data => data != null && data.GetString(SchedulerConstants.JobInput) == input),
                A<CancellationToken>._))
            .MustHaveHappenedOnceExactly());
        context.ActionLog.GetLatest().Should().ContainSingle()
            .Which.Should().Match<DashboardActionLogEntry>(entry => entry.Action == "TriggerJobWithData" && entry.Succeeded);
    }

    /// <summary>
    /// A viewer may trigger nothing, so the page offers no Run again and says nothing of what it would need,
    /// as it says nothing of any other control a viewer cannot use.
    /// </summary>
    [Test]
    public void AViewerIsOfferedNoRunAgainAndToldNothingOfIt()
    {
        context.WithOperatorRole(SchedulerAccess.View);
        GivenExecution(Entry() with { Succeeded = false, Input = "{}" });

        IRenderedComponent<ExecutionDetail> page = Render("entry-1");

        page.WaitForAssertion(() => page.Find("[data-testid=execution-input]").TextContent.Should().Be("{}"));
        page.FindAll("[data-testid=execution-run-again]").Should().BeEmpty();
        page.FindAll("[data-testid=execution-run-again-withheld]").Should().BeEmpty();
    }

    [Test]
    public void AnExecutionThatIsGoneIsSaidToBeGone()
    {
        A.CallTo(() => context.Api.GetExecution(A<string>._, A<string>._, A<CancellationToken>._))
            .Returns((DashboardHistoryEntry?) null);

        IRenderedComponent<ExecutionDetail> page = Render("trimmed");

        page.WaitForAssertion(() =>
            page.Find("[data-testid=not-found]").TextContent.Should().Contain("Execution 'trimmed' was not found: it may have been trimmed from the history",
                "a row the retention sweep took is the ordinary reason a link from an old listing finds nothing"));
        page.Find("[data-testid=page-header] h1").TextContent.Should().Be("Execution not found");
        page.Find("[data-testid=not-found] a").GetAttribute("href").Should().Be("quartz/history");
    }

    [Test]
    public void ATargetThatServesNoSingleExecutionsSaysSoWithoutARetry()
    {
        A.CallTo(() => context.Api.GetExecution(A<string>._, A<string>._, A<CancellationToken>._))
            .Throws(new NotSupportedException("the target is older than 4.3"));

        IRenderedComponent<ExecutionDetail> page = Render("entry-1");

        page.WaitForAssertion(() =>
        {
            page.Find("[data-testid=execution-unavailable]").TextContent.Should().Contain("does not serve single executions");
            page.MainContent().GetAttribute("data-testid").Should().Be("execution-unavailable", "it stands in for the run");
            page.FindAll("button").Should().BeEmpty("asking again will not make an older host serve the route");
        });
    }

    [Test]
    public void AReadThatFailsIsShownAsAnError()
    {
        A.CallTo(() => context.Api.GetExecution(A<string>._, A<string>._, A<CancellationToken>._))
            .Throws(new InvalidOperationException("the database went away"));

        IRenderedComponent<ExecutionDetail> page = Render("entry-1");

        page.WaitForAssertion(() => page.Markup.Should().Contain("the database went away"));
    }

    [Test]
    public void TheReadOnlyDashboardShowsTheSamePage()
    {
        using DashboardComponentContext readOnly = new(options => options.ReadOnly = true);
        readOnly.WithScheduler();
        A.CallTo(() => readOnly.Api.GetExecution(A<string>._, A<string>._, A<CancellationToken>._))
            .Returns(Entry() with { Log = "a captured line" });

        IRenderedComponent<ExecutionDetail> page = readOnly.Render<ExecutionDetail>(parameters => parameters.Add(p => p.EntryId, "entry-1"));

        page.WaitForAssertion(() =>
        {
            page.Find("[data-testid=execution-log]").TextContent.Should().Be("a captured line",
                "the page only reads, so read-only mode takes nothing from it");
            page.FindAll("button:not(.qz-key-badge-copy):not([data-testid=refresh])").Should().BeEmpty(
                "nothing on the page changes a scheduler; the key badges' copy buttons only touch the clipboard, and Refresh only reads");
        });
    }

    [Test]
    public void AHistoryRowLinksToItsExecution()
    {
        A.CallTo(() => context.Api.QueryExecutions(A<DashboardHistoryQuery>._, A<CancellationToken>._))
            .Returns(TestData.Dashboard.Page<DashboardHistoryEntry>([
                Entry() with { EntryId = "entry-1" },
                Entry() with { JobName = "unnamed", EntryId = null }
            ]));

        IRenderedComponent<History> page = context.Render<History>();

        page.WaitForAssertion(() =>
        {
            var links = page.FindAll("[data-testid=history-execution-link]");
            links.Should().ContainSingle("a row a store left unnamed has no page to open, so it gets no link");
            links[0].GetAttribute("href").Should().EndWith("history/entry-1");
        });
    }

    [Test]
    public void BackReturnsToTheHistoryListing()
    {
        GivenExecution(Entry());

        IRenderedComponent<ExecutionDetail> page = Render("entry-1");

        page.WaitForAssertion(() =>
        {
            IElement link = page.Find("[data-testid=execution-back]");
            link.TextContent.Should().Be("Back to execution history");
            link.GetAttribute("href").Should().EndWith("history");
        });
    }

    [Test]
    public void AVisitFromTheTimelineReturnsToThatTimeline()
    {
        GivenExecution(Entry());
        context.Navigate("/quartz/history/entry-1?from=timeline&window=1h&group=housekeeping&pan=15");

        IRenderedComponent<ExecutionDetail> page = Render("entry-1");

        page.WaitForAssertion(() =>
        {
            IElement link = page.Find("[data-testid=execution-back]");
            link.TextContent.Should().Be("Back to timeline",
                "the run was opened from the timeline, so Back names that page");
            link.GetAttribute("href").Should().EndWith("timeline?window=1h&group=housekeeping&pan=15",
                "the timeline's window, group and pan travel with the link so Back restores the view");
        });
    }

    [Test]
    public void AVisitFromAJobReturnsToThatJob()
    {
        GivenExecution(Entry());
        context.Navigate("/quartz/history/entry-1?from=job&jobGroup=billing&jobName=release-stale");

        IRenderedComponent<ExecutionDetail> page = Render("entry-1");

        page.WaitForAssertion(() =>
        {
            IElement link = page.Find("[data-testid=execution-back]");
            link.TextContent.Should().Be("Back to job",
                "the run was opened from the job, so Back names that page");
            link.GetAttribute("href").Should().EndWith("jobs/billing/release-stale");
        });
    }

    [Test]
    public void AnUnknownFromFallsBackToExecutionHistory()
    {
        GivenExecution(Entry());
        context.Navigate("/quartz/history/entry-1?from=something-unknown");

        IRenderedComponent<ExecutionDetail> page = Render("entry-1");

        page.WaitForAssertion(() =>
        {
            IElement link = page.Find("[data-testid=execution-back]");
            link.TextContent.Should().Be("Back to execution history",
                "an unrecognised from= value is treated as no origin, so the page falls back to the history listing");
            link.GetAttribute("href").Should().EndWith("history");
        });
    }

    [Test]
    public async Task TheDefaultSingleReadPicksTheRowOutOfTheListing()
    {
        IQuartzApiClient client = A.Fake<IQuartzApiClient>(options => options.CallsBaseMethods());
        DashboardHistoryEntry wanted = Entry() with { EntryId = "entry-2", Log = "lines" };
        A.CallTo(() => client.QueryExecutions(A<DashboardHistoryQuery>._, A<CancellationToken>._))
            .Returns(TestData.Dashboard.Page<DashboardHistoryEntry>([Entry(), wanted]));

        (await client.GetExecution(TestData.SchedulerName, "entry-2")).Should().BeSameAs(wanted,
            "a client an application wrote against 4.2 still opens a row, with whatever its listing carries");
        (await client.GetExecution(TestData.SchedulerName, "missing")).Should().BeNull();

        A.CallTo(() => client.QueryExecutions(
                A<DashboardHistoryQuery>.That.Matches(q => q.SchedulerName == TestData.SchedulerName && q.Take == PagedQuery.All),
                A<CancellationToken>._))
            .MustHaveHappened();
    }

    /// <summary>A cell's text with its markup's line breaks and indentation read as single spaces.</summary>
    private static string Words(string text) => System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ").Trim();

    private IRenderedComponent<ExecutionDetail> Render(string entryId)
    {
        return context.Render<ExecutionDetail>(parameters => parameters.Add(p => p.EntryId, entryId));
    }

    private void GivenExecution(DashboardHistoryEntry entry)
    {
        A.CallTo(() => context.Api.GetExecution(A<string>._, A<string>._, A<CancellationToken>._))
            .Returns(entry);
    }

    private static DashboardHistoryEntry Entry()
    {
        return TestData.Dashboard.HistoryEntry(TimeSpan.FromMilliseconds(1500)) with { EntryId = "entry-1" };
    }

    private static JobDetailDto StoredJob()
    {
        return new JobDetailDto(
            "DummyJob",
            "DummyGroup",
            "Quartz.Tests.AspNetCore.Support.DummyJob",
            Description: null,
            Durable: false,
            RequestsRecovery: false,
            ConcurrentExecutionDisallowed: false,
            PersistJobDataAfterExecution: false,
            JobDataMap: new JobDataMap());
    }

    /// <summary>
    /// Refresh reads the run again with it left on screen: a run whose log was still being written shows the rest.
    /// </summary>
    [Test]
    public void RefreshReadsTheRunAgainAndKeepsItOnScreen()
    {
        GivenExecution(Entry() with { Log = "a captured line" });
        IRenderedComponent<ExecutionDetail> page = Render("entry-1");
        page.WaitForAssertion(() => page.Find("[data-testid=execution-log]").TextContent.Should().Be("a captured line"));

        GivenExecution(Entry() with { Log = "two captured lines" });
        page.Find("[data-testid=page-header] [data-testid=refresh]").Click();

        page.WaitForAssertion(() => page.Find("[data-testid=execution-log]").TextContent.Should().Be("two captured lines"));
        A.CallTo(() => context.Api.GetExecution(A<string>._, "entry-1", A<CancellationToken>._)).MustHaveHappenedTwiceExactly();
    }

    /// <summary>
    /// A Refresh still out as the page moves to another run is dropped when it answers: it would otherwise put the first
    /// run back over the second.
    /// </summary>
    [Test]
    public void ARefreshThatAnswersAfterThePageMovedToAnotherRunIsDropped()
    {
        TaskCompletionSource<DashboardHistoryEntry?> refresh = new();
        A.CallTo(() => context.Api.GetExecution(A<string>._, "entry-1", A<CancellationToken>._))
            .ReturnsNextFromSequence(
                new ValueTask<DashboardHistoryEntry?>(Entry() with { Log = "the first run" }),
                new ValueTask<DashboardHistoryEntry?>(refresh.Task));
        A.CallTo(() => context.Api.GetExecution(A<string>._, "entry-2", A<CancellationToken>._))
            .Returns(Entry() with { EntryId = "entry-2", Log = "the second run" });
        IRenderedComponent<ExecutionDetail> page = Render("entry-1");
        page.WaitForAssertion(() => page.Find("[data-testid=execution-log]").TextContent.Should().Be("the first run"));

        page.Find("[data-testid=refresh]").Click();
        page.Render(parameters => parameters.Add(p => p.EntryId, "entry-2"));
        page.WaitForAssertion(() => page.Find("[data-testid=execution-log]").TextContent.Should().Be("the second run"));
        int rendersSoFar = page.RenderCount;

        refresh.SetResult(Entry() with { Log = "the first run, read again" });

        page.WaitForAssertion(() => page.RenderCount.Should().BeGreaterThan(rendersSoFar, "the refresh has answered"));
        page.Find("[data-testid=execution-log]").TextContent.Should().Be("the second run", "the page shows the run it is on");
    }

    /// <summary>
    /// A Refresh that fails keeps the run on screen, marked stale beside the time it was read, rather than putting the
    /// error in its place.
    /// </summary>
    [Test]
    public void ARefreshThatFailsKeepsTheRunMarkedStale()
    {
        GivenExecution(Entry() with { Log = "a captured line" });
        IRenderedComponent<ExecutionDetail> page = Render("entry-1");
        page.WaitForAssertion(() => page.Find("[data-testid=execution-log]").TextContent.Should().Be("a captured line"));

        A.CallTo(() => context.Api.GetExecution(A<string>._, A<string>._, A<CancellationToken>._))
            .Throws(new InvalidOperationException("the database went away"));
        page.Find("[data-testid=refresh]").Click();

        page.WaitForAssertion(() => page.Find("[data-testid=stale-marker]").GetAttribute("title").Should().Contain("the database went away"));
        page.Find("[data-testid=execution-log]").TextContent.Should().Be("a captured line");
        page.FindAll(".qz-error-alert").Should().BeEmpty("the run read before is still the run");
    }

    /// <summary>
    /// The run's page has the detail pages' header: the job's key on the left, the result and the link to the job on the
    /// right, and the way back under the title.
    /// </summary>
    [Test]
    public void TheRunsJobIsOnTheLeftAndItsResultOnTheRight()
    {
        GivenExecution(Entry());

        IRenderedComponent<ExecutionDetail> page = Render("entry-1");

        page.WaitForAssertion(() => page.Find("[data-testid=detail-summary] .qz-detail-key .qz-key-badge").Should().NotBeNull());
        page.Find("[data-testid=detail-summary] .qz-detail-meta .qz-state-indicator").Should().NotBeNull();
        page.Find("[data-testid=execution-job-link]").GetAttribute("href").Should().Contain("jobs/");
        page.Find("[data-testid=page-header] .qz-page-header-below [data-testid=execution-back]").Should().NotBeNull();
    }
}
