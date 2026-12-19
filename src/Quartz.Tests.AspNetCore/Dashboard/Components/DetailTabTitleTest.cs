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

using Bunit;

using FakeItEasy;

using Quartz.Dashboard.Components.Pages;
using Quartz.Dashboard.Services;
using Quartz.Tests.AspNetCore.Dashboard.Support;
using Quartz.Tests.AspNetCore.Support;

namespace Quartz.Tests.AspNetCore.Dashboard.Components;

/// <summary>
/// A detail page's tab names the thing it shows first, then what kind of thing it is, so several open detail tabs, and a
/// narrow one, still tell apart (#4506). Every one read "Job Detail · Quartz.NET" and the like.
/// </summary>
public class DetailTabTitleTest
{
    private DashboardComponentContext context = null!;

    [SetUp]
    public void SetUp()
    {
        context = new DashboardComponentContext();
        context.WithScheduler();

        // Each answers that the thing is gone: the tab still names it from the address the reader followed, and says it
        // is not found, as the heading does.
        A.CallTo(() => context.Api.GetJobDetail(A<string>._, A<JobKeyDto>._, A<CancellationToken>._))
            .Throws(new KeyNotFoundException("gone"));
        A.CallTo(() => context.Api.GetTrigger(A<string>._, A<TriggerKeyDto>._, A<CancellationToken>._))
            .Throws(new KeyNotFoundException("gone"));
    }

    [TearDown]
    public void TearDown()
    {
        context.Dispose();
    }

    [Test]
    public void AJobsTabNamesTheJobFirst()
    {
        IRenderedComponent<TestHeadAndBody> document = context.Render<TestHeadAndBody>(parameters => parameters
            .AddChildContent<JobDetail>(page => page.Add(x => x.Group, "reports").Add(x => x.Name, "nightly")));

        document.WaitForAssertion(() => Titles(document).Should().Equal(["reports.nightly · Job not found · Quartz.NET"]));
        document.Find("h1").TextContent.Should().Be("Job not found", "a page that loaded would read Job Detail");
    }

    /// <summary>A job that is there: the tab names it, then the kind of thing it is, and the heading is the page's.</summary>
    [Test]
    public void AJobThatIsThereNamesItInTheTabAndThePageInTheHeading()
    {
        A.CallTo(() => context.Api.GetJobDetail(A<string>._, A<JobKeyDto>._, A<CancellationToken>._))
            .Returns(new JobDetailDto("nightly", "reports", "Quartz.Tests.AspNetCore.Support.DummyJob", Description: null, Durable: true,
                RequestsRecovery: false, ConcurrentExecutionDisallowed: false, PersistJobDataAfterExecution: false, JobDataMap: new JobDataMap()));

        IRenderedComponent<TestHeadAndBody> document = context.Render<TestHeadAndBody>(parameters => parameters
            .AddChildContent<JobDetail>(page => page.Add(x => x.Group, "reports").Add(x => x.Name, "nightly")));

        // Read once the job is drawn: a page still loading reads "Job Detail" too.
        document.WaitForAssertion(() => document.Find("[data-testid=detail-summary]").Should().NotBeNull());
        Titles(document).Should().Equal(["reports.nightly · Job · Quartz.NET"]);
        document.Find("h1").TextContent.Should().Be("Job Detail", "the heading stays as it was; the tab is what several of are open");
    }

    [Test]
    public void ATriggersTabNamesTheTriggerFirst()
    {
        IRenderedComponent<TestHeadAndBody> document = context.Render<TestHeadAndBody>(parameters => parameters
            .AddChildContent<TriggerDetail>(page => page.Add(x => x.Group, "reports").Add(x => x.Name, "nightly-trigger")));

        document.WaitForAssertion(() => Titles(document).Should().Equal(["reports.nightly-trigger · Trigger not found · Quartz.NET"]));
        document.Find("h1").TextContent.Should().Be("Trigger not found");
    }

    [Test]
    public void ACalendarsTabNamesTheCalendarFirst()
    {
        IRenderedComponent<TestHeadAndBody> document = context.Render<TestHeadAndBody>(parameters => parameters
            .AddChildContent<CalendarDetail>(page => page.Add(x => x.CalendarName, "holidays")));

        document.WaitForAssertion(() => Titles(document).Should().Equal(["holidays · Calendar not found · Quartz.NET"]));
        document.Find("h1").TextContent.Should().Be("Calendar not found");
    }

    /// <summary>
    /// An execution's tab names the job that ran, once the run is read, and the application when one is named, as every
    /// title ends.
    /// </summary>
    [Test]
    public void AnExecutionsTabNamesItsJobFirst()
    {
        context.Options.ApplicationName = "Fueling admin";
        A.CallTo(() => context.Api.GetExecution(A<string>._, A<string>._, A<CancellationToken>._))
            .Returns(TestData.Dashboard.HistoryEntry(TimeSpan.FromSeconds(1)) with { EntryId = "entry-1" });

        IRenderedComponent<TestHeadAndBody> document = context.Render<TestHeadAndBody>(parameters => parameters
            .AddChildContent<ExecutionDetail>(page => page.Add(x => x.EntryId, "entry-1")));

        document.WaitForAssertion(() => Titles(document).Should().Equal(["DummyGroup.DummyJob · Execution · Quartz.NET · Fueling admin"]));
        document.Find("h1").TextContent.Should().Be("Execution");
    }

    /// <summary>
    /// A run that is not there has no job to name: the tab says the page is an execution that was not found, as its
    /// heading does.
    /// </summary>
    [Test]
    public void AnExecutionThatIsNotThereSaysSoInItsTab()
    {
        A.CallTo(() => context.Api.GetExecution(A<string>._, A<string>._, A<CancellationToken>._))
            .Returns((DashboardHistoryEntry?) null);

        IRenderedComponent<TestHeadAndBody> document = context.Render<TestHeadAndBody>(parameters => parameters
            .AddChildContent<ExecutionDetail>(page => page.Add(x => x.EntryId, "missing")));

        document.WaitForAssertion(() => Titles(document).Should().Equal(["Execution not found · Quartz.NET"]));
        document.Find("h1").TextContent.Should().Be("Execution not found");
    }

    private static List<string> Titles(IRenderedComponent<TestHeadAndBody> document)
    {
        return document.FindAll("title").Select(static title => title.TextContent).ToList();
    }
}
