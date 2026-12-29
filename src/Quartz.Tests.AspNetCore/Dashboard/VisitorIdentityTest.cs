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

using Microsoft.AspNetCore.Components.Authorization;

using Quartz.Dashboard.Services;
using Quartz.Tests.AspNetCore.Dashboard.Support;

namespace Quartz.Tests.AspNetCore.Dashboard;

/// <summary>When two principals are one visitor, and when a circuit knows who came back to it.</summary>
public class VisitorIdentityTest
{
    [Test]
    public void AVisitorIsWhatIsSaidOfThem()
    {
        string visitor = VisitorIdentity.Of(Visitor("cookie", new Claim("sub", "1"), new Claim("role", "admin")));

        VisitorIdentity.Of(Visitor("bearer", new Claim("role", "admin"), new Claim("sub", "1"))).Should().Be(visitor, "neither the order nor the way they signed in says who it is");
        VisitorIdentity.Of(Visitor("cookie", new Claim("sub", "2"), new Claim("role", "admin"))).Should().NotBe(visitor);
        VisitorIdentity.Of(Visitor("cookie", new Claim("sub", "1"))).Should().NotBe(visitor, "a role was taken from them");
        VisitorIdentity.Of(Visitor("cookie", new Claim("sub", "1", null, "another issuer"), new Claim("role", "admin"))).Should().NotBe(visitor);
        VisitorIdentity.Of(Visitor(authenticationType: null, new Claim("sub", "1"), new Claim("role", "admin"))).Should().NotBe(visitor, "nobody has signed in");
        VisitorIdentity.Of(HostCircuit.Anonymous).Should().Be(VisitorIdentity.Of(new ClaimsPrincipal())).And.NotBe(visitor);
    }

    [Test]
    public void ATokenThatWasRenewedIsTheSameVisitors()
    {
        string visitor = VisitorIdentity.Of(Visitor("bearer", new Claim("sub", "1"), new Claim("exp", "1000"), new Claim("jti", "a"), new Claim("uti", "a"), new Claim("aio", "a")));

        VisitorIdentity.Of(Visitor("bearer", new Claim("sub", "1"), new Claim("exp", "2000"), new Claim("jti", "b"), new Claim("uti", "b"), new Claim("aio", "b"))).Should().Be(visitor);
    }

    /// <summary>Blazor names the visitor of a returning connection only to a provider that takes one.</summary>
    [Test]
    public async Task AProviderThatFindsTheVisitorItselfIsNotWaitedFor()
    {
        using DashboardConnection connection = new(new OwnProvider());
        await connection.OnConnectionDownAsync(null!, CancellationToken.None);
        Task back = connection.WhenBack(CancellationToken.None);
        connection.IsAway.Should().BeTrue();
        back.IsCompleted.Should().BeFalse();

        await connection.OnConnectionUpAsync(null!, CancellationToken.None);

        connection.IsAway.Should().BeFalse();
        await back.WaitAsync(TimeSpan.FromSeconds(10));
    }

    private static ClaimsPrincipal Visitor(string? authenticationType, params Claim[] claims) => new(new ClaimsIdentity(claims, authenticationType));

    private sealed class OwnProvider : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() => Task.FromResult(new AuthenticationState(HostCircuit.Admin));
    }
}
