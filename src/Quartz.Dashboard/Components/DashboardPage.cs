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

using Quartz.Dashboard.Components.Shared;
using Quartz.Dashboard.Services;

namespace Quartz.Dashboard.Components;

/// <summary>
/// What every page of the dashboard derives from: a page that runs only for a visitor who may open it, however they got
/// to it, and only for as long as they may.
/// </summary>
/// <remarks>
/// <para>
/// A request for a page is authorized by its endpoint. Inside an application's own Blazor app the application's router
/// opens the page in a circuit, with no request, so the page asks for itself (<see cref="PageGate" />).
/// </para>
/// <para>
/// The instance that router creates only does that (<see cref="IsGate" />): none of the page's own code runs in it. Once
/// the visitor is admitted it draws a second instance, which is the page, and removes that one when they no longer are. A
/// page that is not the visitor's any more thus ends as every page does, by being disposed, and starts from nothing for
/// whoever is admitted next.
/// </para>
/// <para>
/// The dashboard's own router (<see cref="Routes" />) asks before it draws anything, so its pages are the page at once.
/// </para>
/// <para>
/// Only the dashboard's pages derive from it, because each has to start its markup with <see cref="IsGate" />.
/// </para>
/// </remarks>
public abstract class DashboardPage : ComponentBase, IHandleAfterRender, IDisposable
{
    private PageGate? _gate;
    private Dictionary<string, object?> _parameters = [];
    private bool _started;
    private bool _rendered;
    private bool _disposed;

    private protected DashboardPage()
    {
    }

    [Inject]
    private PageAuthorization PageAuthorization { get; set; } = null!;

    [Inject]
    private SchedulerState SchedulerState { get; set; } = null!;

    [Inject]
    private ToastService ToastService { get; set; } = null!;

    [Inject]
    private SchedulerAuthorization SchedulerAuthorization { get; set; } = null!;

    [Inject]
    private IQuartzApiClient ApiClient { get; set; } = null!;

    /// <summary>The dashboard's own router, or <see langword="null" /> in an application's.</summary>
    [CascadingParameter]
    private Routes? DashboardRoutes { get; set; }

    /// <summary>The instance that asked for this one, or <see langword="null" /> where a router created it.</summary>
    [CascadingParameter]
    private DashboardPage? OpenedBy { get; set; }

    /// <summary>
    /// Whether this instance only asks for the page. A page starts its markup with it, and draws <see cref="Gate" /> and
    /// nothing else then.
    /// </summary>
    private protected bool IsGate => DashboardRoutes is null && OpenedBy is null;

    /// <summary>The page for a visitor who may open it, <see cref="PageNotAuthorized" /> for one who may not.</summary>
    private protected RenderFragment Gate => builder =>
    {
        if (_gate?.Current is not { } admission)
        {
            return;
        }

        if (!admission.Admitted)
        {
            builder.OpenComponent<PageNotAuthorized>(0);
            builder.AddComponentParameter(1, nameof(PageNotAuthorized.TakesFocus), _gate.TookPageAway);
            builder.CloseComponent();
            return;
        }

        builder.OpenComponent<CascadingValue<DashboardPage>>(2);
        builder.SetKey(admission.Visitor);
        builder.AddComponentParameter(3, nameof(CascadingValue<>.Value), this);
        builder.AddComponentParameter(4, nameof(CascadingValue<>.IsFixed), true);
        builder.AddComponentParameter(5, nameof(CascadingValue<>.ChildContent), (RenderFragment) (content =>
        {
            content.OpenComponent(0, GetType());
            foreach ((string name, object? value) in _parameters)
            {
                content.AddComponentParameter(1, name, value);
            }

            content.CloseComponent();
        }));
        builder.CloseComponent();
    };

    /// <inheritdoc />
    public sealed override async Task SetParametersAsync(ParameterView parameters)
    {
        // Read before anything is awaited: a ParameterView does not outlive the call it was made for.
        parameters.SetParameterProperties(this);

        if (!IsGate)
        {
            if (!_started)
            {
                _started = true;
                await SelectScheduler();
                if (_disposed)
                {
                    return;
                }
            }

            await base.SetParametersAsync(ParameterView.Empty);
            return;
        }

        // What cascades reaches the page by itself.
        Dictionary<string, object?> own = [];
        foreach (ParameterValue parameter in parameters)
        {
            if (!parameter.Cascading)
            {
                own[parameter.Name] = parameter.Value;
            }
        }

        _parameters = own;
        _gate ??= new PageGate(PageAuthorization, SchedulerState, ToastService, InvokeAsync, StateHasChanged, DispatchExceptionAsync);
        await _gate.Ask(GetType());
    }

    /// <summary>
    /// Whether the page this drew took the place of an open one and has the focus to take that was in there. It answers
    /// yes once, to the page's heading (<see cref="PageHeader" />), which can come after the page has read.
    /// </summary>
    internal bool HandOverFocus() => _gate?.HandOverFocus() is true;

    /// <summary>
    /// In an application's router no header selects a scheduler for a visitor who came after another one, whose selection
    /// went with them. The page selects one then, as the header does.
    /// </summary>
    private async Task SelectScheduler()
    {
        if (OpenedBy is null || !SchedulerState.VisitorChanged || SchedulerState.ActiveSchedulerName is not null)
        {
            return;
        }

        try
        {
            List<SchedulerHeaderDto> schedulers = await SchedulerAuthorization.Filter(await ApiClient.GetSchedulers());
            if (!_disposed)
            {
                SchedulerState.AvailableSchedulers = schedulers.AsReadOnly();
                SchedulerState.ActiveSchedulerName ??= SchedulerState.DefaultSchedulerName;
            }
        }
        catch (Exception)
        {
            // The page starts with none, as it does wherever nothing was selected.
        }
    }

    /// <summary>
    /// Whether the visitor there is now may still have the page, for what the page does on its own: it waits while the
    /// browser is gone.
    /// </summary>
    private protected ValueTask<bool> StillAdmitted(CancellationToken cancellationToken) => PageAuthorization.StillAdmitsOnceConnected(cancellationToken);

    /// <summary>What <see cref="ComponentBase" /> does after a render, for the page alone.</summary>
    Task IHandleAfterRender.OnAfterRenderAsync()
    {
        if (IsGate)
        {
            return Task.CompletedTask;
        }

        bool firstRender = !_rendered;
        _rendered = true;
        OnAfterRender(firstRender);
        return OnAfterRenderAsync(firstRender);
    }

    /// <summary>Called when the visitor leaves the page, which then does what <see cref="Leave" /> says.</summary>
    public void Dispose()
    {
        _disposed = true;
        _gate?.Dispose();
        Leave();
        GC.SuppressFinalize(this);
    }

    /// <summary>Lets go of what the page holds. A page that was never started is left too.</summary>
    protected virtual void Leave()
    {
    }
}
