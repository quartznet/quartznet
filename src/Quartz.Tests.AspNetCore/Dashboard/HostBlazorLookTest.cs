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

using System.Security.Claims;

using AngleSharp.Dom;

using Bunit;

using Microsoft.Extensions.DependencyInjection;

using Quartz.Dashboard.Components;
using Quartz.Dashboard.Services;
using Quartz.Tests.AspNetCore.Dashboard.Support;

namespace Quartz.Tests.AspNetCore.Dashboard;

/// <summary>
/// The dashboard's stylesheet applies inside <c>.qz-dashboard</c> only, which an application's own layout does not have.
/// What a page is drawn by brings it there, in the theme the visitor chose.
/// </summary>
public class HostBlazorLookTest
{
    /// <summary>The element a page brings into an application's layout.</summary>
    private const string Embedded = ".qz-dashboard.qz-embedded";

    private static readonly ClaimsPrincipal Admin = HostCircuit.Admin;

    private static readonly OpenedBy[] ApplicationsRouters = [OpenedBy.ApplicationsRouter, OpenedBy.ApplicationsRouterWithoutACascade];

    [Test]
    public async Task APageAndItsMessagesAreInTheElementTheStylesheetAppliesIn([ValueSource(nameof(ApplicationsRouters))] OpenedBy openedBy)
    {
        await using HostCircuit circuit = await HostCircuit.Open(
            StatedBy.AuthorizationPolicyOption, Admin, startsAt: "/quartz/schedulers", openedBy: openedBy);

        circuit.Page.WaitForAssertion(() => circuit.Page.FindAll("[data-testid=page-header]").Should().ContainSingle());
        await circuit.Run(() => circuit.Services.GetRequiredService<ToastService>().Success("Triggered job payroll.nightly."));
        circuit.Page.WaitForAssertion(() => circuit.Page.FindAll(".qz-toast-stack").Should().ContainSingle());

        IElement element = circuit.Page.FindAll(".qz-dashboard").Should().ContainSingle().Which;
        element.ClassList.Should().Contain("qz-embedded");
        element.GetAttribute("data-theme").Should().Be("system");
        element.QuerySelectorAll(".qz-page").Should().ContainSingle();
        element.QuerySelectorAll(".qz-toast-stack").Should().ContainSingle("a message is drawn in the page's colours");
        circuit.Page.FindAll(".qz-page, .qz-toast-stack").Should().HaveCount(2, "nothing is drawn beside the element");
    }

    [Test]
    public async Task WhatStandsInForAPageIsInThatElementToo([ValueSource(nameof(ApplicationsRouters))] OpenedBy openedBy)
    {
        TaskCompletionSource<string[]> read = new();
        await using HostCircuit circuit = await HostCircuit.Open(
            StatedBy.AuthorizationPolicyOption, Admin, startsAt: "/quartz/jobs", openedBy: openedBy, listing: () => read.Task);

        circuit.Page.WaitForAssertion(() => circuit.Page.FindAll(Embedded + " .qz-loading-spinner").Should().ContainSingle());

        await circuit.Run(() => read.SetResult([]));
        circuit.Page.WaitForAssertion(() => circuit.Page.Find(Embedded + " h1").TextContent.Should().Be("No scheduler"));

        await circuit.SignInAs(HostCircuit.SignedIn);
        circuit.Page.WaitForAssertion(() => circuit.Page.FindAll(Embedded + " " + HostCircuit.Refusal).Should().ContainSingle());
    }

    [Test]
    public async Task ThePagesOfTheApplicationHaveNoSuchElement([ValueSource(nameof(ApplicationsRouters))] OpenedBy openedBy)
    {
        await using HostCircuit circuit = await HostCircuit.Open(
            StatedBy.AuthorizationPolicyOption, Admin, startsAt: "/quartz/schedulers", openedBy: openedBy);
        circuit.Page.WaitForAssertion(() => circuit.Page.FindAll(Embedded).Should().ContainSingle());

        circuit.Navigate("/host-page");

        circuit.Page.WaitForAssertion(() => circuit.Page.FindAll(".qz-dashboard").Should().BeEmpty());
    }

    [Test]
    public async Task TheDashboardsOwnLayoutKeepsItsOneElement()
    {
        await using HostCircuit circuit = await HostCircuit.Open(
            StatedBy.AuthorizationPolicyOption, Admin, startsAt: "/quartz/schedulers", openedBy: OpenedBy.DashboardsRouter);

        circuit.Page.WaitForAssertion(() => circuit.Page.FindAll("[data-testid=page-header]").Should().ContainSingle());

        circuit.Page.FindAll(".qz-dashboard").Should().ContainSingle().Which.ClassList.Should().NotContain("qz-embedded",
            "that one fills the window and scrolls inside itself");
    }

    [Test]
    public async Task ThePrerenderIsPaintedInTheThemeTheRequestsCookieCarries()
    {
        await using HostCircuit circuit = await HostCircuit.Open(
            StatedBy.AuthorizationPolicyOption, Admin, policy: static policy => policy.RequireAuthenticatedUser());
        using HttpClient client = circuit.Client();
        client.DefaultRequestHeaders.Add(TestAuthenticationHandler.UserHeader, "admin");
        client.DefaultRequestHeaders.Add("Cookie", "qz_theme=dark");

        string document = await client.GetStringAsync("/quartz/schedulers");

        document.Should().Contain("<div class=\"qz-dashboard qz-embedded\" data-theme=\"dark\">");
    }

    /// <summary>A circuit over long polling has no request, so no cookie: the page turned from dark to light as it started.</summary>
    [Test]
    public async Task TheCircuitStartsInTheThemeThePrerenderWasPaintedIn([ValueSource(nameof(ApplicationsRouters))] OpenedBy openedBy)
    {
        DisplayPreferences painted = new("dark", TimeZoneInfo.Utc.Id, SidebarCollapsed: false, HistoryChartOpen: true);
        await using HostCircuit circuit = await HostCircuit.Open(
            StatedBy.AuthorizationPolicyOption, Admin, startsAt: "/quartz/schedulers", openedBy: openedBy, painted: painted);

        circuit.Page.WaitForAssertion(() => circuit.Page.Find(Embedded).GetAttribute("data-theme").Should().Be("dark"));
        circuit.Schedulers.DisplayPreferences.Should().Be(painted, "the times and History's chart are as the prerender drew them too");

        circuit.Navigate("/quartz/jobs");
        circuit.Page.WaitForAssertion(() => circuit.Page.Find("h1").TextContent.Should().Be("Jobs"));
        circuit.Page.Find(Embedded).GetAttribute("data-theme").Should().Be("dark");
    }

    [Test]
    public async Task ThePrerenderHandsOnWhatItWasPaintedWith([ValueSource(nameof(ApplicationsRouters))] OpenedBy openedBy)
    {
        await using HostCircuit circuit = await HostCircuit.Open(
            StatedBy.AuthorizationPolicyOption, Admin, startsAt: "/quartz/schedulers", openedBy: openedBy);
        circuit.Page.WaitForAssertion(() => circuit.Page.FindAll(Embedded).Should().ContainSingle());
        await circuit.Run(() => circuit.Schedulers.SelectedTheme = "dark");

        // Two gates that both hand it on would be refused: the first one's went with its page.
        circuit.Navigate("/quartz/jobs");
        circuit.Page.WaitForAssertion(() => circuit.Page.Find("h1").TextContent.Should().Be("Jobs"));

        circuit.Persisted.TriggerOnPersisting();

        circuit.Persisted.TryTake(DashboardPage.DisplayPreferencesStateKey, out DisplayPreferences? handedOn).Should().BeTrue();
        handedOn.Should().Be(circuit.Schedulers.DisplayPreferences);
        handedOn!.Theme.Should().Be("dark");
    }
}
