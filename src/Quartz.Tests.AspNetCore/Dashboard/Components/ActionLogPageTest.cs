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

using System.Text.RegularExpressions;

using Bunit;

using Microsoft.Extensions.DependencyInjection;

using Quartz.Dashboard.Components.Pages;
using Quartz.Tests.AspNetCore.Support;

namespace Quartz.Tests.AspNetCore.Dashboard.Components;

/// <summary>
/// The Action Log page: whose log it is.
/// </summary>
public class ActionLogPageTest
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

    /// <summary>
    /// The log is this process's, in its memory, and says so with the process's name: a visitor reading it behind a
    /// load balancer to find who paused a trigger may be on another instance (#4506).
    /// </summary>
    [Test]
    public void TheLogSaysItIsThisProcesssAndHowMuchItKeeps()
    {
        IRenderedComponent<ActionLog> page = context.Render<ActionLog>();

        Regex.Replace(page.Find("[data-testid=action-log-scope]").TextContent, @"\s+", " ").Trim().Should().Be(
            "Kept in this process's memory: the last 250 actions taken through " + Environment.MachineName
            + " since it started. Each instance of the application keeps its own.");
        page.FindAll("[data-testid=action-log-audit]").Should().BeEmpty("no auditor is registered, so the page is the only record it can name");
    }

    /// <summary>
    /// With an <see cref="IOperatorActionAuditor" /> registered the page says it is not the only record: every
    /// action is also handed to the application's audit (#4505).
    /// </summary>
    [Test]
    public void WithAnAuditorTheLogSaysEveryActionIsAlsoHandedToTheApplicationsAudit()
    {
        using DashboardComponentContext audited = new(services: services =>
        {
            services.AddSingleton<Quartz.AspNetCore.OperatorAudit>();
            services.AddSingleton<IOperatorActionAuditor>(new RecordingAuditor());
        });
        audited.WithScheduler();

        IRenderedComponent<ActionLog> page = audited.Render<ActionLog>();

        page.Find("[data-testid=action-log-audit]").TextContent.Should().Be("Every action is also handed to the application's audit.");
    }

    /// <summary>
    /// With no scheduler selected the page is the log of the schedulers the visitor may see.
    /// </summary>
    [Test]
    public void WithNoSchedulerSelectedThePageListsTheSchedulersTheVisitorMaySee()
    {
        using DashboardComponentContext unselected = new();
        unselected.WithSchedulerPolicy("acme");
        unselected.ActionLog.Record("acme", "PauseJob", "reports.nightly", succeeded: true);
        unselected.ActionLog.Record("globex", "PauseJob", "billing.monthly", succeeded: true);

        IRenderedComponent<ActionLog> page = unselected.Render<ActionLog>();

        page.WaitForAssertion(() => page.Markup.Should().Contain("reports.nightly"));
        page.Markup.Should().NotContain("billing.monthly").And.NotContain("globex");
    }

    /// <summary>
    /// A read that is still out when another scheduler is selected does not replace that scheduler's entries.
    /// </summary>
    [Test]
    public async Task AReadThatEndsAfterTheNextOneIsNotShown()
    {
        TaskCompletionSource answer = new();
        context.WithSchedulerPolicy("acme", "globex");
        context.AuthorizationService.Waits.Add("globex", answer.Task);
        context.ActionLog.Record("acme", "PauseJob", "reports.nightly", succeeded: true);
        context.ActionLog.Record("globex", "PauseJob", "billing.monthly", succeeded: true);
        context.SchedulerState.AvailableSchedulers = [TestData.Dashboard.SchedulerHeader("acme"), TestData.Dashboard.SchedulerHeader("globex")];
        context.SchedulerState.ActiveSchedulerName = "globex";
        IRenderedComponent<ActionLog> page = context.Render<ActionLog>();

        await page.InvokeAsync(() => context.SchedulerState.ActiveSchedulerName = "acme");
        page.WaitForAssertion(() => page.Markup.Should().Contain("reports.nightly"));
        await page.InvokeAsync(answer.SetResult);
        await page.InvokeAsync(() => Task.Yield());

        page.Render();
        page.Markup.Should().Contain("reports.nightly").And.NotContain("billing.monthly");
    }
}
