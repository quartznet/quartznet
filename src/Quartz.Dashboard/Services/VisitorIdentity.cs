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
using System.Security.Cryptography;
using System.Text;

namespace Quartz.Dashboard.Services;

/// <summary>
/// Whether two principals are the same visitor: a hash of who they are and what is claimed of them.
/// </summary>
/// <remarks>
/// <para>
/// All claims count, so somebody who has lost a role is another visitor to a policy. What a token is issued with anew
/// each time does not: its times and numbers, Microsoft Entra's <c>uti</c> and <c>aio</c> among them, differ between two
/// requests of one visitor.
/// </para>
/// <para>
/// The name of the authentication type is left out as well. With Windows authentication the page's request and the
/// circuit's connection can negotiate different ones.
/// </para>
/// </remarks>
internal static class VisitorIdentity
{
    private static readonly HashSet<string> IssuedAnew = new(StringComparer.Ordinal) { "exp", "nbf", "iat", "jti", "nonce", "at_hash", "c_hash", "uti", "aio" };

    public static string Of(ClaimsPrincipal visitor)
    {
        SortedSet<string> facts = new(StringComparer.Ordinal);
        foreach (ClaimsIdentity identity in visitor.Identities)
        {
            if (identity.IsAuthenticated)
            {
                facts.Add(Fact("identity", identity.NameClaimType, identity.RoleClaimType));
            }

            foreach (Claim claim in identity.Claims)
            {
                if (!IssuedAnew.Contains(claim.Type))
                {
                    facts.Add(Fact(identity.IsAuthenticated ? "claim" : "unauthenticated", claim.Type, claim.Value, claim.Issuer));
                }
            }
        }

        return Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(Fact([.. facts]))));
    }

    /// <summary>The parts behind their lengths, so that no two lists of parts read the same.</summary>
    private static string Fact(params ReadOnlySpan<string> parts)
    {
        StringBuilder fact = new();
        foreach (string part in parts)
        {
            fact.Append(part.Length).Append(':').Append(part);
        }

        return fact.ToString();
    }
}
