using Bunit;

using FakeItEasy;

using Microsoft.Extensions.Diagnostics.HealthChecks;

using Quartz.Dashboard.Components.Pages;
using Quartz.Dashboard.Services;
using Quartz.Tests.AspNetCore.Support;

namespace Quartz.Tests.AspNetCore.Dashboard.Components;

/// <summary>
/// The Job Detail page's <em>Health</em> panel (#4502): the job's verdict, why, and the window it is held to, from one
/// read of the job alone.
/// </summary>
public class JobDetailHealthTest
{
    private static readonly JobKey Job = new("release-stale", "billing");

    private DashboardComponentContext context = null!;

    [SetUp]
    public void SetUp()
    {
        context = new DashboardComponentContext();
        context.WithScheduler();

        A.CallTo(() => context.Api.GetJobDetail(A<string>._, A<JobKeyDto>._, A<CancellationToken>._))
            .Returns(new JobDetailDto(
                "release-stale",
                "billing",
                "Quartz.Tests.AspNetCore.Support.DummyJob",
                "Releases stale reservations",
                Durable: true,
                RequestsRecovery: false,
                ConcurrentExecutionDisallowed: false,
                PersistJobDataAfterExecution: false,
                JobDataMap: new JobDataMap()));
        A.CallTo(() => context.Api.GetTriggersOfJob(A<string>._, A<JobKeyDto>._, A<CancellationToken>._))
            .Returns(new List<TriggerHeaderDto>());
    }

    [TearDown]
    public void TearDown()
    {
        context.Dispose();
    }

    [Test]
    public void ThePanelSaysTheVerdictWhyAndTheWindow()
    {
        A.CallTo(() => context.Api.GetJobHealth(
                TestData.SchedulerName,
                A<JobHealthQuery>.That.Matches(query => query.IncludeHealthy && query.Jobs != null && query.Jobs.SequenceEqual(new[] { Job })),
                A<CancellationToken>._))
            .Returns(new List<JobHealth>
            {
                new()
                {
                    Job = Job,
                    Status = HealthStatus.Unhealthy,
                    Reasons =
                    [
                        new JobHealthReason { Kind = JobHealthReasonKind.NoSuccessWithin, Status = HealthStatus.Unhealthy, SucceededWithin = TimeSpan.FromHours(2), JudgedFromUtc = TestData.Dashboard.FiredAt },
                        new JobHealthReason { Kind = JobHealthReasonKind.TriggerInError, Status = HealthStatus.Degraded, Trigger = new TriggerKey("nightly", "billing") }
                    ],
                    Requirement = new JobSuccessRequirement(TimeSpan.FromHours(2), HealthStatus.Unhealthy)
                }
            });

        IRenderedComponent<JobDetail> page = Render();

        page.WaitForAssertion(() =>
        {
            page.Find(".qz-job-health-status .qz-state-label").TextContent.Should().Be("Unhealthy");
            page.Find(".qz-job-health-status .qz-state-indicator").ClassList.Should().Contain("qz-state-error");
            Words(page.Find("[data-testid=job-health-late]").TextContent).Should().Be("no success in 2 h", "a window reads as the dashboard's durations do");
            page.Find("[data-testid=job-health-late]").NextElementSibling!.TextContent.Trim().Should().Be("never succeeded");
            page.Find("[data-testid=job-health-trigger-in-error]").GetAttribute("href").Should().Be("quartz/triggers/billing/nightly");
            Words(page.Find("[data-testid=job-health-window]").TextContent).Should().Contain("must succeed within 2 h;").And.Contain("Unhealthy").And.Contain("when late");
            page.Find("[data-testid=job-health-window] .qz-job-health-window-line").GetAttribute("title").Should().Be("02:00:00");
            page.Find("[data-testid=job-health-window] .qz-job-health-window-line > .qz-state-indicator").Should().NotBeNull(
                "the status sits in the line's own flex row, centred on the words rather than on its dot's baseline");
        });
        A.CallTo(() => context.Api.GetJobHealth(A<string>._, A<JobHealthQuery>._, A<CancellationToken>._)).MustHaveHappenedOnceExactly();
    }

    /// <summary>
    /// The verdict comes before the runs it is made from: the Health panel is above Runs, with its own failing reason.
    /// </summary>
    [Test]
    public void TheHealthPanelIsAboveTheRuns()
    {
        A.CallTo(() => context.Api.GetJobRunStatus(A<string>._, A<JobKeyDto>._, A<CancellationToken>._))
            .Returns(new JobRunStatus(TestData.SchedulerName, Job, TestData.Dashboard.FiredAt, JobRunResult.Failed) { ConsecutiveFailures = 2 });
        A.CallTo(() => context.Api.GetJobHealth(A<string>._, A<JobHealthQuery>._, A<CancellationToken>._))
            .Returns(new List<JobHealth>
            {
                new()
                {
                    Job = Job,
                    Status = HealthStatus.Degraded,
                    Reasons = [new JobHealthReason { Kind = JobHealthReasonKind.Failing, Status = HealthStatus.Degraded, ConsecutiveFailures = 2 }]
                }
            });

        IRenderedComponent<JobDetail> page = Render();

        page.WaitForAssertion(() => page.Find("[data-testid=job-run-status]"));
        List<string> headings = [.. page.FindAll("h2").Select(heading => heading.TextContent.Trim())];
        headings.IndexOf("Health").Should().BeGreaterThanOrEqualTo(0).And.BeLessThan(headings.IndexOf("Runs"), "the verdict is read first");
        page.Find("[data-testid=job-health] [data-testid=job-health-failing]").TextContent.Trim().Should().Be("failing ×2",
            "the panel keeps its failing reason: the list of reasons is the point of it");
    }

    [Test]
    public void AHealthyJobWithNoWindowSaysSo()
    {
        A.CallTo(() => context.Api.GetJobHealth(A<string>._, A<JobHealthQuery>._, A<CancellationToken>._))
            .Returns(new List<JobHealth> { new() { Job = Job, Status = HealthStatus.Healthy, Reasons = [] } });

        IRenderedComponent<JobDetail> page = Render();

        page.WaitForAssertion(() =>
        {
            page.Find(".qz-job-health-status .qz-state-indicator").ClassList.Should().Contain("qz-state-success");
            page.Find(".qz-job-health-why").TextContent.Trim().Should().Be("Nothing needs attention.");
            page.Find("[data-testid=job-health-window]").TextContent.Trim().Should().Be("no success window");
        });
    }

    /// <summary>
    /// A source that cannot say, a host older than 4.10 or a client of your own, leaves the panel out, as the run
    /// status panel is left out.
    /// </summary>
    [Test]
    public void ASourceThatCannotSayLeavesThePanelOut()
    {
        IRenderedComponent<JobDetail> page = Render();

        page.WaitForAssertion(() => page.Find(".qz-table"));
        page.FindAll("[data-testid=job-health]").Should().BeEmpty();
    }

    /// <summary>A window's words with their no-break spaces read as spaces.</summary>
    private static string Words(string text) => text.Replace(Quartz.Dashboard.Components.Shared.DisplayValueHelper.NoBreakSpace, ' ').Trim();

    private IRenderedComponent<JobDetail> Render()
    {
        return context.Render<JobDetail>(parameters => parameters
            .Add(x => x.Group, "billing")
            .Add(x => x.Name, "release-stale"));
    }
}
