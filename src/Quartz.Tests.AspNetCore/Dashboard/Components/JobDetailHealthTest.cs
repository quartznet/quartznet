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
            page.Find("[data-testid=job-health-late]").TextContent.Trim().Should().Be("no success in 02:00:00");
            page.Find("[data-testid=job-health-late]").NextElementSibling!.TextContent.Trim().Should().Be("never succeeded");
            page.Find("[data-testid=job-health-trigger-in-error]").GetAttribute("href").Should().Be("quartz/triggers/billing/nightly");
            page.Find("[data-testid=job-health-window]").TextContent.Should().Contain("must succeed within 02:00:00").And.Contain("Unhealthy").And.Contain("when late");
        });
        A.CallTo(() => context.Api.GetJobHealth(A<string>._, A<JobHealthQuery>._, A<CancellationToken>._)).MustHaveHappenedOnceExactly();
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

    private IRenderedComponent<JobDetail> Render()
    {
        return context.Render<JobDetail>(parameters => parameters
            .Add(x => x.Group, "billing")
            .Add(x => x.Name, "release-stale"));
    }
}
