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

using System.Diagnostics.CodeAnalysis;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;

namespace Quartz.Dashboard;

/// <summary>
/// Who an endpoint admits, read off the endpoint, for the places the dashboard decides it without <c>UseAuthorization</c>:
/// a file of the host's served under the dashboard's path, and a page opened in a circuit.
/// </summary>
internal static class EndpointPolicy
{
    /// <summary>
    /// The policy <c>UseAuthorization</c> holds a request to <paramref name="endpoint" /> to: what the endpoint states,
    /// combined, with the requirements an attribute states about itself joining it, or the <c>FallbackPolicy</c> when it
    /// states nothing. <see langword="null" /> when there is nothing to hold it to.
    /// </summary>
    public static async Task<AuthorizationPolicy?> Of(IAuthorizationPolicyProvider provider, Endpoint? endpoint)
    {
        if (!IsStatedBy(endpoint))
        {
            return await provider.GetFallbackPolicyAsync().ConfigureAwait(false);
        }

        EndpointMetadataCollection metadata = endpoint.Metadata;
        AuthorizationPolicy? policy = await AuthorizationPolicy.CombineAsync(
                provider,
                metadata.GetOrderedMetadata<IAuthorizeData>(),
                metadata.GetOrderedMetadata<AuthorizationPolicy>())
            .ConfigureAwait(false);

        IAuthorizationRequirement[] requirements =
        [
            .. metadata.GetOrderedMetadata<IAuthorizationRequirementData>().SelectMany(static data => data.GetRequirements())
        ];
        if (requirements.Length == 0)
        {
            return policy;
        }

        AuthorizationPolicy stated = new AuthorizationPolicyBuilder().AddRequirements(requirements).Build();
        return policy is null ? stated : AuthorizationPolicy.Combine(policy, stated);
    }

    /// <summary>Whether <paramref name="endpoint" /> says anything about authorization beyond allowing anonymous.</summary>
    public static bool IsStatedBy([NotNullWhen(true)] Endpoint? endpoint)
    {
        return endpoint is not null
            && (endpoint.Metadata.GetMetadata<IAuthorizeData>() is not null
                || endpoint.Metadata.GetMetadata<AuthorizationPolicy>() is not null
                || endpoint.Metadata.GetMetadata<IAuthorizationRequirementData>() is not null);
    }
}
