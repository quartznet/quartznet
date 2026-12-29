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

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Endpoints;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;

namespace Quartz.Dashboard.Services;

/// <summary>
/// Whether the visitor of a circuit may open a page of the dashboard: whoever a request for its address would be
/// answered for.
/// </summary>
/// <remarks>
/// <para>
/// Inside an application's own Blazor app the application's router opens the dashboard's pages, in a circuit that is the
/// application's too. Going from page to page makes no request for <c>UseAuthorization</c> to answer, so
/// <see cref="Components.DashboardPage" /> asks here.
/// </para>
/// <para>
/// What it asks is what the page's endpoint states, so it does not matter where the application said it:
/// <see cref="QuartzDashboardOptions.AuthorizationPolicy" />, <c>RequireAuthorization()</c> on what
/// <c>MapQuartzDashboard</c> returns, or its <c>FallbackPolicy</c>.
/// </para>
/// <para>
/// The visitor is the one the circuit was signed in as. A policy's authentication schemes are not run, and the policy is
/// given no resource: there is no request to do either with. A policy that needs one refuses.
/// </para>
/// </remarks>
internal sealed class PageAuthorization
{
    private readonly IOptions<QuartzDashboardOptions> options;
    private readonly IAuthorizationPolicyProvider policyProvider;
    private readonly IAuthorizationService authorizationService;
    private readonly AuthenticationStateProvider authenticationStateProvider;
    private readonly EndpointDataSource? endpoints;

    public PageAuthorization(
        IOptions<QuartzDashboardOptions> options,
        IAuthorizationPolicyProvider policyProvider,
        IAuthorizationService authorizationService,
        AuthenticationStateProvider authenticationStateProvider,
        EndpointDataSource? endpoints = null)
    {
        this.options = options;
        this.policyProvider = policyProvider;
        this.authorizationService = authorizationService;
        this.authenticationStateProvider = authenticationStateProvider;
        this.endpoints = endpoints;
    }

    /// <summary>
    /// Whether the visitor may open <paramref name="page" />, the type of the page's component. A page mapped more than
    /// once opens for a visitor every one of its endpoints admits.
    /// </summary>
    public async ValueTask<bool> Admits(Type page)
    {
        bool mapped = false;
        foreach (Endpoint endpoint in endpoints?.Endpoints ?? [])
        {
            if (endpoint.Metadata.GetMetadata<ComponentTypeMetadata>()?.Type == page)
            {
                mapped = true;
                if (!await Admits(endpoint).ConfigureAwait(false))
                {
                    return false;
                }
            }
        }

        return mapped || await Admits(endpoint: null).ConfigureAwait(false);
    }

    private async ValueTask<bool> Admits(Endpoint? endpoint)
    {
        if (endpoint?.Metadata.GetMetadata<IAllowAnonymous>() is not null)
        {
            return true;
        }

        AuthorizationPolicy? policy = await PolicyOf(endpoint).ConfigureAwait(false);
        if (policy is null)
        {
            // A page that is mapped and states nothing is open. One that nothing maps was never offered: that the
            // application's router knows it does not say who may have it.
            return endpoint is not null;
        }

        AuthenticationState visitor = await authenticationStateProvider.GetAuthenticationStateAsync().ConfigureAwait(false);
        AuthorizationResult result = await authorizationService.AuthorizeAsync(visitor.User, resource: null, policy).ConfigureAwait(false);
        return result.Succeeded;
    }

    /// <summary>
    /// What the endpoint is held to, the dashboard's own policy standing in where it states nothing: the application's
    /// router can know the pages though <c>MapQuartzDashboard</c> never put the policy on them.
    /// </summary>
    private Task<AuthorizationPolicy?> PolicyOf(Endpoint? endpoint)
    {
        string? policyName = options.Value.AuthorizationPolicy;
        return EndpointPolicy.IsStatedBy(endpoint) || string.IsNullOrWhiteSpace(policyName)
            ? EndpointPolicy.Of(policyProvider, endpoint)
            : AuthorizationPolicy.CombineAsync(policyProvider, [new AuthorizeAttribute(policyName)]);
    }
}
