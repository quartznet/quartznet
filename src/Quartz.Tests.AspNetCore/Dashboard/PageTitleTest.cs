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

using System.Net;
using System.Text.RegularExpressions;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

using Quartz.Tests.AspNetCore.Dashboard.Support;

namespace Quartz.Tests.AspNetCore.Dashboard;

/// <summary>
/// The browser's tab and history entry name the page, then Quartz.NET (#4506). The title is in the prerendered document,
/// so it is there before any script runs, and it is the only one: a second <c>&lt;title&gt;</c> ahead of it would be the
/// one the browser shows.
/// </summary>
public class PageTitleTest
{
    [TestCase("/quartz", "Overview · Quartz.NET")]
    [TestCase("/quartz/jobs", "Jobs · Quartz.NET")]
    [TestCase("/quartz/history", "Execution History · Quartz.NET")]
    public async Task EachPageNamesItselfInTheTab(string path, string expected)
    {
        string document = await Prerender(path);

        Titles(document).Should().Equal([expected],
            "every page had one title, Quartz.NET Dashboard, so neither a tab nor a history entry said which page it was");
    }

    [Test]
    public async Task UnderACustomPathThePageStillNamesItself()
    {
        string document = await Prerender("/admin/scheduler/jobs", options => options.DashboardPath = "/admin/scheduler");

        Titles(document).Should().Equal(["Jobs · Quartz.NET"]);
    }

    /// <summary>
    /// A dashboard inside an application ends every title with the application's name, so a history entry says which
    /// application's Jobs it was (#4506).
    /// </summary>
    [Test]
    public async Task TheApplicationsNameEndsEveryTitle()
    {
        string document = await Prerender("/quartz/jobs", options => options.ApplicationName = "Fueling admin");

        Titles(document).Should().Equal(["Jobs · Quartz.NET · Fueling admin"]);
    }

    /// <summary>
    /// The way back is a path in the application, under its path base: here a custom dashboard path under a path base,
    /// where the prerender's base URI is the path base and the circuit's is the dashboard root.
    /// </summary>
    [Test]
    public async Task TheWayBackIsUnderTheApplicationsPathBase()
    {
        string document = await Prerender(
            "/app/admin/scheduler/jobs",
            options =>
            {
                options.DashboardPath = "/admin/scheduler";
                options.ApplicationPath = "/admin";
                options.ApplicationName = "Fueling admin";
            },
            pathBase: "/app");

        Regex.Match(document, "<a [^>]*data-testid=\"sidebar-back\"[^>]*>").Value.Should().Contain("href=\"/app/admin\"");
    }

    /// <summary>
    /// Integrated into an application's own Blazor root, the page's title reaches the application's head outlet, which
    /// the dashboard already needs there for its stylesheet.
    /// </summary>
    [Test]
    public async Task IntegratedIntoAnApplicationThePageNamesItselfThroughTheApplicationsHeadOutlet()
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddQuartz();
        builder.Services.AddQuartzDashboard();

        await using WebApplication app = builder.Build();
        app.UseAntiforgery();
        RazorComponentsEndpointConventionBuilder blazor = app.MapRazorComponents<TestHostDocument>().AddInteractiveServerRenderMode();
        app.MapQuartzDashboard(blazor).AllowAnonymous();

        string document = await Get(app, "/quartz/jobs");

        Titles(document).Should().Equal(["Jobs · Quartz.NET"]);
    }

    /// <summary>The text of every <c>&lt;title&gt;</c> in <paramref name="document" />, in order, decoded.</summary>
    internal static List<string> Titles(string document)
    {
        return Regex.Matches(document, "<title>(.*?)</title>", RegexOptions.Singleline)
            .Select(static match => WebUtility.HtmlDecode(match.Groups[1].Value))
            .ToList();
    }

    /// <summary>The page at <paramref name="path" />, as the standalone dashboard prerenders it.</summary>
    internal static async Task<string> Prerender(string path, Action<QuartzDashboardOptions>? configure = null, string? pathBase = null)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddQuartz();
        builder.Services.AddQuartzDashboard(configure);

        await using WebApplication app = builder.Build();
        if (pathBase is not null)
        {
            // UsePathBase only affects routing when UseRouting is (re-)registered after it
            app.UsePathBase(pathBase);
            app.UseRouting();
        }

        app.UseAntiforgery();
        app.MapQuartzDashboard().AllowAnonymous();

        return await Get(app, path);
    }

    private static async Task<string> Get(WebApplication app, string path)
    {
        await app.StartAsync();
        try
        {
            using HttpClient client = app.GetTestClient();
            using HttpResponseMessage response = await client.GetAsync(path);
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            return await response.Content.ReadAsStringAsync();
        }
        finally
        {
            await app.StopAsync();
        }
    }
}
