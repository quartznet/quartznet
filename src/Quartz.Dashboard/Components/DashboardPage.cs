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

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;

using Quartz.Dashboard.Services;

namespace Quartz.Dashboard.Components;

/// <summary>
/// What every page of the dashboard derives from: a page that starts only for a visitor who may open it, however they got
/// to it.
/// </summary>
/// <remarks>
/// <para>
/// A request for a page is authorized by its endpoint. Inside an application's own Blazor app the application's router
/// opens the page in a circuit, with no request, so the page asks for itself (<see cref="PageAuthorization" />). Until the
/// answer is yes none of its own code runs, neither its initialization nor what it does after a render: it reads nothing
/// and subscribes to nothing.
/// </para>
/// <para>
/// A page asks again whenever its parameters are set, and an application that cascades its authentication state sets one
/// each time the visitor signs in or out. That is what <c>AuthorizeRouteView</c> does for the application's own pages.
/// </para>
/// <para>
/// The dashboard's own router (<see cref="Routes" />) opens pages without asking. Only the dashboard's own document renders
/// it, and a circuit starts it only with what that document sent to a visitor whose request was authorized.
/// </para>
/// </remarks>
public abstract class DashboardPage : ComponentBase, IHandleAfterRender, IDisposable
{
    private int _question;
    private bool _admitted;
    private bool _renderedAdmitted;
    private bool _disposed;

    [Inject]
    private PageAuthorization PageAuthorization { get; set; } = null!;

    /// <summary>The dashboard's own router, or <see langword="null" /> in an application's.</summary>
    [CascadingParameter]
    private Routes? DashboardRoutes { get; set; }

    /// <summary>
    /// The visitor, where the application cascades them. Taken so that the parameters are set again when they change; who
    /// they are is asked of the circuit, which knows with or without the cascade.
    /// </summary>
    [CascadingParameter]
    private Task<AuthenticationState>? Visitor { get; set; }

    /// <summary>
    /// Whether the visitor may not open this page. A page starts its markup with it, and draws
    /// <see cref="Shared.PageNotAuthorized" /> and nothing else then.
    /// </summary>
    protected bool Refused => !_admitted;

    /// <inheritdoc />
    public sealed override async Task SetParametersAsync(ParameterView parameters)
    {
        // Read before anything is awaited: a ParameterView does not outlive the call it was made for.
        parameters.SetParameterProperties(this);

        if (DashboardRoutes is not null)
        {
            _admitted = true;
        }
        else
        {
            int question = ++_question;
            bool admitted = await PageAuthorization.Admits(GetType());
            if (question != _question || _disposed)
            {
                // Asked again since, which decides, or left: a page that is started once disposed would end the circuit.
                return;
            }

            _admitted = admitted;
            if (!admitted)
            {
                StateHasChanged();
                return;
            }
        }

        await base.SetParametersAsync(ParameterView.Empty);
    }

    /// <summary>
    /// What <see cref="ComponentBase" /> does after a render, for the renders with the page in them. The refusal is
    /// rendered by the same component, and the first render the page hears of is the first of its own.
    /// </summary>
    Task IHandleAfterRender.OnAfterRenderAsync()
    {
        if (!_admitted)
        {
            return Task.CompletedTask;
        }

        bool firstRender = !_renderedAdmitted;
        _renderedAdmitted = true;
        OnAfterRender(firstRender);
        return OnAfterRenderAsync(firstRender);
    }

    /// <summary>Called when the visitor leaves the page, which then does what <see cref="Leave" /> says.</summary>
    public void Dispose()
    {
        _disposed = true;
        Leave();
        GC.SuppressFinalize(this);
    }

    /// <summary>Lets go of what the page holds. A page that was never started is left too.</summary>
    protected virtual void Leave()
    {
    }
}
