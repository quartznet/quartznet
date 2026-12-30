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
using Microsoft.AspNetCore.Components.Rendering;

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
/// The layout there is the application's, which has neither the scheduler picker nor the toasts of the dashboard's own,
/// nor the element its stylesheet applies in. So the gate draws that element around the page, selects the default
/// scheduler before it draws a page that shows one, says so instead of that page where there is none, and draws what an
/// action did above the page. While the schedulers are listed, a heading and a spinner stand in the page's place
/// (<see cref="SchedulersLoading" />). A page that needs none is drawn while they are.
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
    /// <summary>
    /// The key the display preferences cross from an application's prerender into its circuit under. Not the one of the
    /// dashboard's own layout, which an application can draw its pages in: a key is written once in a document.
    /// </summary>
    internal const string DisplayPreferencesStateKey = "Quartz.Dashboard.Page.DisplayPreferences";

    private PageGate? _gate;
    private PersistingComponentStateSubscription _persistingSubscription;
    private Dictionary<string, object?> _parameters = [];
    private bool _rendered;
    private bool _disposed;

    /// <summary>Whom the page itself is drawn for, or <see langword="null" /> while something else is in its place.</summary>
    private string? _drawnFor;

    /// <summary>The last search for a scheduler, and how many there have been: only the last one's answer is used.</summary>
    private Task _search = Task.CompletedTask;
    private int _searches;
    private bool _searching;
    private string? _searchError;

    /// <summary>
    /// Whether the heading that stands while the schedulers are listed has the focus, or <see langword="null" /> while no
    /// such heading is drawn.
    /// </summary>
    private bool? _waitingFocus;

    /// <summary>Whether what had the focus has gone, Retry or the heading that waited, so the next heading takes it.</summary>
    private bool _focusLeftBehind;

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

    [Inject]
    private PersistentComponentState ApplicationState { get; set; } = null!;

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

    /// <summary>
    /// Whether the page shows one scheduler, and in an application's router is not drawn while there is none, one that is
    /// being looked for included.
    /// </summary>
    private protected virtual bool NeedsScheduler => true;

    /// <summary>
    /// The page for a visitor who may open it, <see cref="PageNotAuthorized" /> for one who may not, in the element that
    /// gives either the dashboard's look.
    /// </summary>
    private protected RenderFragment Gate => builder =>
    {
        if (_gate?.Current is not { } admission)
        {
            _drawnFor = null;
            _waitingFocus = null;
            return;
        }

        builder.OpenElement(0, "div");
        builder.AddAttribute(1, "class", "qz-dashboard qz-embedded");
        builder.AddAttribute(2, "data-theme", SchedulerState.SelectedTheme);
        if (admission.Admitted)
        {
            // Above the page and no part of it: what an action did is said until it goes by itself.
            builder.OpenComponent<ToastHost>(3);
            builder.CloseComponent();

            builder.OpenComponent<CascadingValue<DashboardPage>>(4);
            builder.SetKey(admission.Visitor);
            builder.AddComponentParameter(5, nameof(CascadingValue<>.Value), this);
            builder.AddComponentParameter(6, nameof(CascadingValue<>.IsFixed), true);
            builder.AddComponentParameter(7, nameof(CascadingValue<>.ChildContent), (RenderFragment) (content => InPlaceOfThePage(content, admission.Visitor)));
            builder.CloseComponent();
        }
        else
        {
            _drawnFor = null;
            _waitingFocus = null;
            builder.OpenComponent<PageNotAuthorized>(8);
            builder.AddComponentParameter(9, nameof(PageNotAuthorized.TakesFocus), _gate.TookPageAway);
            builder.CloseComponent();
        }

        builder.CloseElement();
    };

    /// <summary>
    /// The page, once there is a scheduler for it to be about if it needs one. A page that is drawn stays, whatever is
    /// selected then.
    /// </summary>
    private void InPlaceOfThePage(RenderTreeBuilder builder, string visitor)
    {
        if (_drawnFor != visitor)
        {
            _drawnFor = null;
            if (NeedsScheduler && _searching)
            {
                _waitingFocus ??= false;
                builder.OpenComponent<SchedulersLoading>(0);
                builder.CloseComponent();
                return;
            }

            // The heading that waited goes here. It is read now: a browser may report a blur as it removes the heading.
            _focusLeftBehind |= _waitingFocus is true;
            _waitingFocus = null;

            if (NeedsScheduler && SchedulerState.ActiveSchedulerName is null)
            {
                builder.OpenComponent<NoScheduler>(1);
                // Drawn anew after each search, so that its heading takes the focus of the Retry that went.
                builder.SetKey(_searches);
                builder.AddComponentParameter(2, nameof(NoScheduler.Error), _searchError);
                builder.AddComponentParameter(3, nameof(NoScheduler.OnRetry), EventCallback.Factory.Create(this, Retry));
                builder.CloseComponent();
                return;
            }

            _drawnFor = visitor;
        }

        builder.OpenComponent(4, GetType());
        foreach ((string name, object? value) in _parameters)
        {
            builder.AddComponentParameter(5, name, value);
        }

        builder.CloseComponent();
    }

    /// <inheritdoc />
    public sealed override async Task SetParametersAsync(ParameterView parameters)
    {
        // Read before anything is awaited: a ParameterView does not outlive the call it was made for.
        parameters.SetParameterProperties(this);

        if (!IsGate)
        {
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
        if (_gate is null)
        {
            // The prerender had the cookies of its request. A circuit may have no request to read them from, and would
            // draw the page again in another theme.
            if (ApplicationState.TryTakeFromJson(DisplayPreferencesStateKey, out DisplayPreferences? prerendered) && prerendered is not null)
            {
                SchedulerState.Apply(prerendered);
            }

            _persistingSubscription = ApplicationState.RegisterOnPersisting(PersistDisplayPreferences);
            _gate = new PageGate(PageAuthorization, SchedulerState, ToastService, InvokeAsync, Draw, DispatchExceptionAsync);
            if (NeedsScheduler)
            {
                SchedulerState.OnSchedulerChanged += OnSchedulerSelected;
            }
        }

        await _gate.Ask(GetType());

        // A prerender waits for this, and so has the page rather than the spinner.
        await _search;
    }

    private Task PersistDisplayPreferences()
    {
        ApplicationState.PersistAsJson(DisplayPreferencesStateKey, SchedulerState.DisplayPreferences);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Whether the heading drawn now takes the focus: the page this drew took the place of an open one and has the focus to
    /// take that was in there, or what had it has gone, Retry or the heading that waited. It answers yes once, to the
    /// heading drawn then (<see cref="PageHeader" />, <see cref="NoScheduler" />, <see cref="SchedulersLoading" />), which
    /// can come after the page has read.
    /// </summary>
    internal bool HandOverFocus()
    {
        bool takes = _gate?.HandOverFocus() is true || _focusLeftBehind;
        _focusLeftBehind = false;
        return takes;
    }

    /// <summary>
    /// Says that the heading that waits for the schedulers has the focus, or that it went elsewhere. What a heading says
    /// once it is not drawn, as it may late, is not heard.
    /// </summary>
    internal void WaitingHeadingHasFocus(bool focused)
    {
        if (_waitingFocus is not null)
        {
            _waitingFocus = focused;
        }
    }

    /// <summary>
    /// The gate's render. Where the page is not drawn yet and nothing is selected, a scheduler is looked for.
    /// </summary>
    private void Draw()
    {
        if (_gate!.Current is { Admitted: true } admission && admission.Visitor != _drawnFor)
        {
            SearchForScheduler(admission.Visitor);
        }

        StateHasChanged();
    }

    private void SearchForScheduler(string visitor)
    {
        // A search that is still out is not this one, whatever it answers.
        int number = ++_searches;
        _searchError = null;
        _searching = SchedulerState.ActiveSchedulerName is null;
        if (_searching)
        {
            _search = SelectScheduler(visitor, number);
        }
    }

    /// <summary>
    /// Selects the default scheduler of those the visitor may see, as the picker in the header of the dashboard's own
    /// layout does. An application's layout has none.
    /// </summary>
    private async Task SelectScheduler(string visitor, int number)
    {
        List<SchedulerHeaderDto>? schedulers = null;
        string? error = null;
        try
        {
            schedulers = await SchedulerAuthorization.Filter(await ApiClient.GetSchedulers());
        }
        catch (Exception exception)
        {
            error = exception.Message;
        }

        if (_disposed || number != _searches || _gate?.Current is not { Admitted: true } current || current.Visitor != visitor)
        {
            // Asked for by a visitor who has left, or for a page that has.
            return;
        }

        _searching = false;
        _searchError = error;
        if (schedulers is not null)
        {
            SchedulerState.AvailableSchedulers = schedulers.AsReadOnly();
            if (SchedulerState.ActiveSchedulerName is null)
            {
                // Said to a page that is this visitor's. Until one is drawn, what listens is the page of the visitor
                // before, which would read everything again and then be removed.
                SchedulerState.Select(SchedulerState.DefaultSchedulerName, announce: _drawnFor == visitor);
            }
        }

        StateHasChanged();
    }

    private void Retry()
    {
        if (_gate?.Current is { Admitted: true } admission)
        {
            _focusLeftBehind = true;
            SearchForScheduler(admission.Visitor);
        }
    }

    /// <summary>A scheduler selected while something else is in the page's place is what the page was waiting for.</summary>
    private void OnSchedulerSelected(object? sender, EventArgs e)
    {
        if (_drawnFor is null)
        {
            _ = InvokeAsync(StateHasChanged);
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
        if (_gate is not null)
        {
            _gate.Dispose();
            _persistingSubscription.Dispose();
            SchedulerState.OnSchedulerChanged -= OnSchedulerSelected;
        }

        Leave();
        GC.SuppressFinalize(this);
    }

    /// <summary>Lets go of what the page holds. A page that was never started is left too.</summary>
    protected virtual void Leave()
    {
    }
}
