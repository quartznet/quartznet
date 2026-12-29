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
using Microsoft.AspNetCore.Components.Server.Circuits;

namespace Quartz.Dashboard.Services;

/// <summary>
/// Whether the circuit has a browser at the other end, and knows whose it is, and for whom it does what the browser sends.
/// </summary>
/// <remarks>
/// <para>
/// Blazor keeps a circuit for a while after its connection is lost. When a connection returns, Blazor first gives it to
/// the circuit and then names the visitor who came with it. What a page does on its own, polling and streaming, waits for
/// both, so that it goes on for whoever is there then.
/// </para>
/// <para>
/// What the browser sends, a click for one, is for the visitor its page is drawn for. What that starts can take longer
/// than they stay, and is theirs all the same.
/// </para>
/// </remarks>
internal class DashboardConnection : CircuitHandler, IDisposable
{
    private readonly AuthenticationStateProvider authenticationStateProvider;
    private readonly Lock sync = new();
    private TaskCompletionSource? away;
    private bool connected = true;

    /// <summary>Whom the page is drawn for, and who that is (<see cref="VisitorIdentity" />).</summary>
    private Tuple<string, ClaimsPrincipal>? drawnFor;

    /// <summary>The same as it was when what runs now came from the browser.</summary>
    private readonly AsyncLocal<Tuple<string, ClaimsPrincipal>?> actingFor = new();

    public DashboardConnection(AuthenticationStateProvider authenticationStateProvider)
    {
        this.authenticationStateProvider = authenticationStateProvider;
        authenticationStateProvider.AuthenticationStateChanged += OnVisitorReported;
    }

    /// <summary>Whether nobody is there, or it is not known yet who.</summary>
    public virtual bool IsAway
    {
        get
        {
            lock (sync)
            {
                return away is not null;
            }
        }
    }

    /// <summary>Completes once somebody is there: at once while the browser is connected.</summary>
    public virtual Task WhenBack(CancellationToken cancellationToken)
    {
        lock (sync)
        {
            return away is null ? Task.CompletedTask : away.Task.WaitAsync(cancellationToken);
        }
    }

    /// <summary>The visitor whose event is running, or <see langword="null" /> where none is.</summary>
    public ClaimsPrincipal? ActingFor => actingFor.Value?.Item2;

    /// <summary>Whether what runs is somebody's who has left: another visitor has come since the browser sent it.</summary>
    public bool IsActingForSomebodyWhoLeft => actingFor.Value is { } acting && acting.Item1 != Volatile.Read(ref drawnFor)?.Item1;

    /// <summary>Says whom a page is drawn for.</summary>
    public void IsDrawnFor(string visitor, ClaimsPrincipal user) => Volatile.Write(ref drawnFor, Tuple.Create(visitor, user));

    public override Func<CircuitInboundActivityContext, Task> CreateInboundActivityHandler(Func<CircuitInboundActivityContext, Task> next)
    {
        return async context =>
        {
            actingFor.Value = Volatile.Read(ref drawnFor);
            await next(context).ConfigureAwait(false);
        };
    }

    public override Task OnConnectionDownAsync(Circuit circuit, CancellationToken cancellationToken)
    {
        lock (sync)
        {
            connected = false;
            away ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        return Task.CompletedTask;
    }

    public override Task OnConnectionUpAsync(Circuit circuit, CancellationToken cancellationToken)
    {
        lock (sync)
        {
            connected = true;
            if (authenticationStateProvider is not IHostEnvironmentAuthenticationStateProvider)
            {
                // Blazor names the visitor only to a provider that takes it: this one finds out by itself.
                Back();
            }
        }

        return Task.CompletedTask;
    }

    public void Dispose()
    {
        authenticationStateProvider.AuthenticationStateChanged -= OnVisitorReported;
    }

    private void OnVisitorReported(Task<AuthenticationState> visitor)
    {
        lock (sync)
        {
            if (connected)
            {
                Back();
            }
        }
    }

    private void Back()
    {
        away?.TrySetResult();
        away = null;
    }
}
