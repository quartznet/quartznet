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
/// Whether the visitor of a circuit may open the dashboard's pages: whoever a request for them would be answered for.
/// </summary>
/// <remarks>
/// <para>
/// Inside an application's own Blazor app the application's router opens the dashboard's pages, in a circuit that is the
/// application's too. Going from page to page makes no request for <c>UseAuthorization</c> to answer, so the dashboard's
/// layout asks here.
/// </para>
/// <para>
/// What it asks is what the pages' endpoints state, so it does not matter where the application said it:
/// <see cref="QuartzDashboardOptions.AuthorizationPolicy" />, <c>RequireAuthorization()</c> on what
/// <c>MapQuartzDashboard</c> returns, or its <c>FallbackPolicy</c>. The layout is not told which page it holds, so where
/// an application states something more about one of them, all of them ask for it.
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

    public async ValueTask<bool> AdmitsVisitor()
    {
        // A set, because the pages mostly share a policy: a provider that keeps its policies hands out the same
        // requirements for every page, and each is then asked once.
        HashSet<IAuthorizationRequirement> requirements = [];
        foreach (Endpoint? page in Pages())
        {
            if (page?.Metadata.GetMetadata<IAllowAnonymous>() is not null)
            {
                continue;
            }

            if (await PolicyOf(page).ConfigureAwait(false) is { } policy)
            {
                requirements.UnionWith(policy.Requirements);
            }
            else if (page is null)
            {
                // Pages that are mapped and state nothing are open. Pages that nothing maps were never offered: that the
                // application's router knows them does not say who may have them.
                return false;
            }
        }

        if (requirements.Count == 0)
        {
            return true;
        }

        AuthenticationState visitor = await authenticationStateProvider.GetAuthenticationStateAsync().ConfigureAwait(false);
        AuthorizationResult result = await authorizationService.AuthorizeAsync(visitor.User, resource: null, requirements).ConfigureAwait(false);
        return result.Succeeded;
    }

    /// <summary>
    /// The endpoints of the dashboard's pages, or one <see langword="null" /> where there are none: the application's
    /// router can know the pages though nothing mapped them.
    /// </summary>
    private List<Endpoint?> Pages()
    {
        List<Endpoint?> pages = [];
        foreach (Endpoint endpoint in endpoints?.Endpoints ?? [])
        {
            if (endpoint.Metadata.GetMetadata<ComponentTypeMetadata>()?.Type.Assembly == typeof(PageAuthorization).Assembly)
            {
                pages.Add(endpoint);
            }
        }

        return pages.Count > 0 ? pages : [null];
    }

    /// <summary>What the endpoint is held to, the dashboard's own policy standing in where it states nothing.</summary>
    private Task<AuthorizationPolicy?> PolicyOf(Endpoint? endpoint)
    {
        string? policyName = options.Value.AuthorizationPolicy;
        return EndpointPolicy.IsStatedBy(endpoint) || string.IsNullOrWhiteSpace(policyName)
            ? EndpointPolicy.Of(policyProvider, endpoint)
            : AuthorizationPolicy.CombineAsync(policyProvider, [new AuthorizeAttribute(policyName)]);
    }
}
