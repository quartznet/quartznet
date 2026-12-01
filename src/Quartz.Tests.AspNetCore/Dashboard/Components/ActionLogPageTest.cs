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

using Quartz.Dashboard.Components.Pages;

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
    }
}
