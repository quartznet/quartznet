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

// A component's public members exist for the renderer. They are not a documented contract.
#pragma warning disable CS1591

using System.Text.Json;

using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;

using Quartz.Dashboard.Components.Shared;
using Quartz.Dashboard.Models;
using Quartz.Dashboard.Services;
using Quartz.Dashboard.Services.Timeline;

namespace Quartz.Dashboard.Components.Pages;

// ComponentBase is named here as well as by the Razor source generator's half of the class: the
// overrides below need it, and docfx compiles this file with a Roslyn older than the one the .NET SDK's
// generator is built against, so the generated half never exists there (build/Build.Docs.cs,
// ToleratedDocfxWarning).
public partial class Timeline : ComponentBase
{
    private const string JobsRefreshStorageKey = "qz-timeline-jobs-refresh";
    private const string TriggersRefreshStorageKey = "qz-timeline-triggers-refresh";

    internal const string CollapsedGroupsStorageKey = "qz-timeline-collapsed";
    internal const string CollapsedJobsStorageKey = "qz-timeline-collapsed-jobs";

    private TriggerActionTarget? _menuTarget;
    private TimelineJobRef? _jobMenuTarget;
    private bool _menuOpensUp;
    private TriggerActionTarget? _actionTarget;
    private TimelineJobRef? _jobActionTarget;
    private bool _showPausePrompt;
    private bool _pauseJob;
    private bool _showUnscheduleConfirm;
    private bool _showDeleteJobConfirm;

    /// <summary>
    /// The actions button whose menu opened a dialog, which focus goes back to as it closes: the menu, and the item
    /// pressed in it, are gone by then.
    /// </summary>
    private ElementReference? _actionsOpener;

    /// <summary>
    /// The heading, where focus goes when the actions button has left the page: a refresh, or the action itself, can
    /// take its row away.
    /// </summary>
    private ElementReference _heading;

    /// <summary>Whether the next render moves focus to <see cref="_heading" />.</summary>
    private bool _focusHeading;

    /// <summary>Keeps the heading the page header draws, as it is drawn.</summary>
    private void CaptureHeading(ElementReference heading) => _heading = heading;

    /// <summary>
    /// Whether the finished runs are this node's alone: the history is kept in this process's memory, and the scheduler
    /// is clustered. Read once per scheduler.
    /// </summary>
    private bool _thisNodeOnly;
    private string? _historyScopeLoadedFor;

    private static readonly RenderFragment ThisNodeOnlyNote = builder =>
    {
        builder.OpenComponent<HistoryScopeNote>(0);
        builder.AddComponentParameter(1, nameof(HistoryScopeNote.TestId), "timeline-node-scope");
        builder.CloseComponent();
    };

    private string _jobsRefreshKey = TimelineService.DefaultJobsRefreshKey;
    private string _triggersRefreshKey = TimelineService.DefaultTriggersRefreshKey;
    private TimeSpan? _jobsRefreshInterval = TimeSpan.FromSeconds(30);
    private TimeSpan? _triggersRefreshInterval = TimeSpan.FromSeconds(5);
    private TimeSpan _elapsedSinceJobsRefresh = TimeSpan.FromHours(24);
    private TimeSpan _elapsedSinceTriggersRefresh = TimeSpan.FromHours(24);
    private bool _refreshPrefsReady;
    private bool _collapsedPrefsReady;
    private TimelineState? _state;
    private TimelineActions? _actions;

    /// <summary>
    /// Cancelled when the reader leaves the page, which stops the reads in flight: their answers would be
    /// thrown away. <see cref="State" /> passes it to every read.
    /// </summary>
    private readonly CancellationTokenSource _cancellation = new();

    [Inject]
    private IServiceProvider Services { get; set; } = null!;

    [Parameter]
    [SupplyParameterFromQuery(Name = "window")]
    public string? WindowQuery { get; set; }

    [Parameter]
    [SupplyParameterFromQuery(Name = "group")]
    public string? GroupQuery { get; set; }

    [Parameter]
    [SupplyParameterFromQuery(Name = "page")]
    public int? PageQuery { get; set; }

    [Parameter]
    [SupplyParameterFromQuery(Name = "pageSize")]
    public int? PageSizeQuery { get; set; }

    [Parameter]
    [SupplyParameterFromQuery(Name = "pan")]
    public int? PanQuery { get; set; }

    private TimeProvider Clock => Services.GetService<TimeProvider>() ?? TimeProvider.System;

    internal TimelineState State => _state ??= new TimelineState(new TimelineService(Api), Clock, _cancellation.Token);

    private TimelineActions Actions => _actions ??= new TimelineActions(
        Api,
        Toasts,
        ActionLog,
        Options.Value,
        LoadTimelineAsync);

    internal string JobsRefreshKey => _jobsRefreshKey;

    internal string TriggersRefreshKey => _triggersRefreshKey;

    internal string TriggersLiveBadge => _triggersRefreshKey == "Off"
        ? "Live · Off"
        : "Live · " + _triggersRefreshKey.Replace("min", " min");

    protected override void OnInitialized()
    {
        Scheduler.OnSchedulerChanged += OnSchedulerChanged;
        Scheduler.OnDisplayChanged += OnDisplayChanged;
    }

    protected override async Task OnParametersSetAsync()
    {
        State.ApplyQuery(WindowQuery, GroupQuery, PageQuery, PageSizeQuery, PanQuery);
        await EnsureCollapsedPreferencesLoadedAsync().ConfigureAwait(true);
        await LoadTimelineAsync().ConfigureAwait(true);
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender && !_refreshPrefsReady)
        {
            await LoadRefreshPreferencesAsync().ConfigureAwait(true);
        }

        if (firstRender && !_collapsedPrefsReady)
        {
            await EnsureCollapsedPreferencesLoadedAsync().ConfigureAwait(true);
            StateHasChanged();
        }

        if (_focusHeading)
        {
            // The reader stays where they pressed the control: the heading is at the page's top.
            _focusHeading = false;
            await _heading.FocusAsync(preventScroll: true).ConfigureAwait(true);
        }

        if (!State.PendingUrlSync)
        {
            return;
        }

        State.PendingUrlSync = false;
        DashboardLink.ReplaceAddress(
            Navigation,
            Options.Value,
            BuildTimelineAddress(State.Window, State.GroupFilter, State.CurrentPage, State.PageSize, State.PanOffset),
            PathsEqual);
    }

    public void Dispose()
    {
        Scheduler.OnSchedulerChanged -= OnSchedulerChanged;
        Scheduler.OnDisplayChanged -= OnDisplayChanged;
        _cancellation.Cancel();
        _cancellation.Dispose();
        GC.SuppressFinalize(this);
    }

    internal async Task OnGroupCollapsedChangedAsync(string jobGroup, bool collapsed)
    {
        await State.SetGroupCollapsedAsync(
            jobGroup,
            collapsed,
            Scheduler.ActiveSchedulerName,
            FormatInstant,
            FormatTick).ConfigureAwait(true);
        _collapsedPrefsReady = true;
        await PersistCollapsedPreferencesAsync().ConfigureAwait(true);
        StateHasChanged();
    }

    internal async Task OnJobCollapsedChangedAsync(TimelineEntityKey jobKey, bool collapsed)
    {
        await State.SetJobCollapsedAsync(
            jobKey,
            collapsed,
            Scheduler.ActiveSchedulerName,
            FormatInstant,
            FormatTick).ConfigureAwait(true);
        _collapsedPrefsReady = true;
        await PersistCollapsedPreferencesAsync().ConfigureAwait(true);
        StateHasChanged();
    }

    internal async Task SetJobsRefreshAsync(string key)
    {
        TimeSpan? interval = TimelineService.ParseJobsRefreshInterval(key);
        if (interval is null && key is not ("Off" or "off"))
        {
            key = TimelineService.DefaultJobsRefreshKey;
            interval = TimelineService.ParseJobsRefreshInterval(key);
        }

        _jobsRefreshKey = string.Equals(key, "off", StringComparison.OrdinalIgnoreCase) ? "Off" : key;
        _jobsRefreshInterval = interval;
        try
        {
            await JsRuntime.InvokeVoidAsync("quartzDashboardPrefs.set", new object?[] { JobsRefreshStorageKey, key }).ConfigureAwait(true);
        }
        catch (JSException)
        {
        }
        catch (InvalidOperationException)
        {
        }

        if (_jobsRefreshInterval is not null)
        {
            await LoadTimelineAsync().ConfigureAwait(true);
        }
        else
        {
            _elapsedSinceJobsRefresh = TimeSpan.Zero;
        }

        StateHasChanged();
    }

    internal async Task SetTriggersRefreshAsync(string key)
    {
        // Coerce old "1s" floor to the new minimum "5s".
        if (string.Equals(key.Trim(), "1s", StringComparison.OrdinalIgnoreCase))
        {
            key = TimelineService.DefaultTriggersRefreshKey;
        }

        TimeSpan? interval = TimelineService.ParseTriggersRefreshInterval(key);
        if (interval is null && key is not ("Off" or "off"))
        {
            key = TimelineService.DefaultTriggersRefreshKey;
            interval = TimelineService.ParseTriggersRefreshInterval(key);
        }

        _triggersRefreshKey = string.Equals(key, "off", StringComparison.OrdinalIgnoreCase) ? "Off" : key;
        _triggersRefreshInterval = interval;
        try
        {
            await JsRuntime.InvokeVoidAsync("quartzDashboardPrefs.set", new object?[] { TriggersRefreshStorageKey, key }).ConfigureAwait(true);
        }
        catch (JSException)
        {
        }
        catch (InvalidOperationException)
        {
        }

        if (_triggersRefreshInterval is not null)
        {
            await RefreshTriggersAsync().ConfigureAwait(true);
        }
        else
        {
            _elapsedSinceTriggersRefresh = TimeSpan.Zero;
        }

        StateHasChanged();
    }

    internal async Task SetNameFilterAsync(string name)
    {
        await State.SetNameFilterAsync(name, Scheduler.ActiveSchedulerName, FormatInstant, FormatTick).ConfigureAwait(true);
        StateHasChanged();
    }

    internal async Task NavigateAsync(TimelineWindow window, string groupFilter, int page, int pageSize, TimeSpan panOffset)
    {
        if (panOffset < TimeSpan.Zero)
        {
            panOffset = TimeSpan.Zero;
        }

        // A new address reaches the page as new parameters, which apply it
        string address = BuildTimelineAddress(window, groupFilter, page, pageSize, panOffset);
        if (!DashboardLink.ReplaceAddress(Navigation, Options.Value, address, PathsEqual))
        {
            State.ApplyNavigation(window, groupFilter, page, pageSize, panOffset);
            await LoadTimelineAsync().ConfigureAwait(true);
            StateHasChanged();
        }
    }

    internal string ExecutionPath(string entryId) =>
        WithTimelineOrigin(DashboardLink.To(Options.Value, "history/" + Uri.EscapeDataString(entryId)));

    internal string JobPath(string group, string name) =>
        WithTimelineOrigin(DashboardLink.To(Options.Value, "jobs/" + Uri.EscapeDataString(group) + "/" + Uri.EscapeDataString(name)));

    internal string TriggerPath(string group, string name) =>
        WithTimelineOrigin(DashboardLink.To(Options.Value, "triggers/" + Uri.EscapeDataString(group) + "/" + Uri.EscapeDataString(name)));

    internal bool IsMenuOpen(TimelineRow row, TimelineTriggerRow trigger) =>
        _menuTarget is not null && SameTrigger(_menuTarget, row, trigger);

    internal bool IsJobMenuOpen(TimelineRow row) =>
        _jobMenuTarget is not null
        && string.Equals(_jobMenuTarget.Row.JobGroup, row.JobGroup, StringComparison.Ordinal)
        && string.Equals(_jobMenuTarget.Row.JobName, row.JobName, StringComparison.Ordinal);

    /// <summary>True while an open job/trigger menu should render above its chevron.</summary>
    internal bool MenuOpensUp => _menuOpensUp;

    internal async Task ToggleTriggerMenuAsync(TimelineTriggerRef target, ElementReference anchor)
    {
        _jobMenuTarget = null;
        if (IsMenuOpen(target.Row, target.Trigger))
        {
            _menuTarget = null;
            _menuOpensUp = false;
            StateHasChanged();
            return;
        }

        // Measure before opening: setting the target first would render the menu below, then flip after await.
        bool opensUp = await MeasureMenuOpensUpAsync(anchor).ConfigureAwait(true);
        _menuTarget = TriggerActionTarget.From(target.Row, target.Trigger);
        _menuOpensUp = opensUp;
        _actionsOpener = anchor;
        StateHasChanged();
    }

    internal async Task ToggleJobMenuAsync(TimelineJobRef target, ElementReference anchor)
    {
        _menuTarget = null;
        if (IsJobMenuOpen(target.Row))
        {
            _jobMenuTarget = null;
            _menuOpensUp = false;
            StateHasChanged();
            return;
        }

        bool opensUp = await MeasureMenuOpensUpAsync(anchor).ConfigureAwait(true);
        _jobMenuTarget = target;
        _menuOpensUp = opensUp;
        _actionsOpener = anchor;
        StateHasChanged();
    }

    private async Task<bool> MeasureMenuOpensUpAsync(ElementReference anchor)
    {
        try
        {
            TimelineService.ActionsMenuSpace space = await JsRuntime.InvokeAsync<TimelineService.ActionsMenuSpace>(
                    "quartzDashboardDom.actionsMenuSpace",
                    anchor)
                .ConfigureAwait(true);
            return TimelineService.ActionsMenuOpensUp(space);
        }
        catch (JSException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            // Prerender / no circuit yet.
            return false;
        }
    }

    internal void PromptPause(TimelineTriggerRef target)
    {
        _menuTarget = null;
        _jobMenuTarget = null;
        _actionTarget = TriggerActionTarget.From(target.Row, target.Trigger);
        _jobActionTarget = null;
        _pauseJob = false;
        _showPausePrompt = true;
        StateHasChanged();
    }

    internal void PromptPauseJob(TimelineJobRef target)
    {
        _menuTarget = null;
        _jobMenuTarget = null;
        _actionTarget = null;
        _jobActionTarget = target;
        _pauseJob = true;
        _showPausePrompt = true;
        StateHasChanged();
    }

    internal async Task ResumeTriggerAsync(TimelineTriggerRef target)
    {
        _menuTarget = null;
        _jobMenuTarget = null;
        string? schedulerName = Scheduler.ActiveSchedulerName;
        if (!string.IsNullOrWhiteSpace(schedulerName))
        {
            await Actions.ResumeTriggerAsync(schedulerName, target.Trigger.Group, target.Trigger.Name).ConfigureAwait(true);
        }

        StateHasChanged();
    }

    internal async Task ResumeJobAsync(TimelineJobRef target)
    {
        _menuTarget = null;
        _jobMenuTarget = null;
        string? schedulerName = Scheduler.ActiveSchedulerName;
        if (!string.IsNullOrWhiteSpace(schedulerName))
        {
            await Actions.ResumeJobAsync(schedulerName, target.Row.JobGroup, target.Row.JobName).ConfigureAwait(true);
        }

        StateHasChanged();
    }

    internal async Task ResetTriggerAsync(TimelineTriggerRef target)
    {
        _menuTarget = null;
        _jobMenuTarget = null;
        string? schedulerName = Scheduler.ActiveSchedulerName;
        if (!string.IsNullOrWhiteSpace(schedulerName))
        {
            await Actions.ResetTriggerAsync(schedulerName, target.Trigger.Group, target.Trigger.Name).ConfigureAwait(true);
        }

        StateHasChanged();
    }

    internal async Task RunNowAsync(TimelineTriggerRef target)
    {
        _menuTarget = null;
        _jobMenuTarget = null;
        string? schedulerName = Scheduler.ActiveSchedulerName;
        if (!string.IsNullOrWhiteSpace(schedulerName))
        {
            await Actions.RunNowAsync(schedulerName, target.Row.JobGroup, target.Row.JobName).ConfigureAwait(true);
            // TriggerJob can return before the fire is listed; a second triggers pass catches it without
            // waiting for the interval.
            await RefreshTriggersAsync().ConfigureAwait(true);
        }

        StateHasChanged();
    }

    internal async Task RunJobNowAsync(TimelineJobRef target)
    {
        _menuTarget = null;
        _jobMenuTarget = null;
        string? schedulerName = Scheduler.ActiveSchedulerName;
        if (!string.IsNullOrWhiteSpace(schedulerName))
        {
            await Actions.RunNowAsync(schedulerName, target.Row.JobGroup, target.Row.JobName).ConfigureAwait(true);
            await RefreshTriggersAsync().ConfigureAwait(true);
        }

        StateHasChanged();
    }

    internal void PromptUnschedule(TimelineTriggerRef target)
    {
        _menuTarget = null;
        _jobMenuTarget = null;
        _actionTarget = TriggerActionTarget.From(target.Row, target.Trigger);
        _showUnscheduleConfirm = true;
        StateHasChanged();
    }

    internal void PromptDeleteJob(TimelineJobRef target)
    {
        _menuTarget = null;
        _jobMenuTarget = null;
        _jobActionTarget = target;
        _showDeleteJobConfirm = true;
        StateHasChanged();
    }

    private async void OnSchedulerChanged(object? sender, EventArgs e)
    {
        // Drop A's rows and menus before LoadOperations / the new load await: ActiveSchedulerName
        // is already B, so a Run now (or tick) in that gap must not still see A's keys.
        _menuTarget = null;
        _jobMenuTarget = null;
        _actionTarget = null;
        _jobActionTarget = null;
        _showPausePrompt = false;
        _showUnscheduleConfirm = false;
        _showDeleteJobConfirm = false;
        State.ResetPage();
        State.ClearRows();
        await LoadTimelineAsync().ConfigureAwait(true);
        await InvokeAsync(StateHasChanged).ConfigureAwait(true);
    }

    /// <summary>
    /// The time zone changed: the axis is labelled again in it and the page drawn again, on the window and
    /// page it is on. Nothing is read; the bars' tooltips take the zone at the next refresh.
    /// </summary>
    private void OnDisplayChanged(object? sender, EventArgs e)
    {
        _ = InvokeAsync(() =>
        {
            State.RelabelAxis(FormatTick);
            StateHasChanged();
        });
    }

    private Task OnPageChangedAsync(int page) =>
        NavigateAsync(State.Window, State.GroupFilter, page, State.PageSize, State.PanOffset);

    private void OnMenuBackdropClicked()
    {
        _menuTarget = null;
        _jobMenuTarget = null;
    }

    private Task CancelPauseAsync()
    {
        _showPausePrompt = false;
        return Task.CompletedTask;
    }

    private Task CancelUnscheduleAsync()
    {
        _showUnscheduleConfirm = false;
        return Task.CompletedTask;
    }

    private Task CancelDeleteJobAsync()
    {
        _showDeleteJobConfirm = false;
        return Task.CompletedTask;
    }

    private async Task PauseConfirmedAsync(string? reason)
    {
        bool pauseJob = _pauseJob;
        TriggerActionTarget? triggerTarget = _actionTarget;
        TimelineJobRef? jobTarget = _jobActionTarget;
        _showPausePrompt = false;
        string? schedulerName = Scheduler.ActiveSchedulerName;
        if (!string.IsNullOrWhiteSpace(schedulerName))
        {
            PauseDetails details = ActionLog.PauseDetailsFor(reason);
            if (pauseJob && jobTarget is not null)
            {
                await Actions.PauseJobAsync(schedulerName, jobTarget.Row.JobGroup, jobTarget.Row.JobName, details)
                    .ConfigureAwait(true);
            }
            else if (triggerTarget is not null)
            {
                await Actions.PauseTriggerAsync(schedulerName, triggerTarget.TriggerGroup, triggerTarget.TriggerName, details)
                    .ConfigureAwait(true);
            }
        }

        StateHasChanged();
    }

    private async Task UnscheduleTriggerAsync()
    {
        TriggerActionTarget? target = _actionTarget;
        _showUnscheduleConfirm = false;
        string? schedulerName = Scheduler.ActiveSchedulerName;
        if (target is not null && !string.IsNullOrWhiteSpace(schedulerName))
        {
            await Actions.UnscheduleTriggerAsync(schedulerName, target.TriggerGroup, target.TriggerName).ConfigureAwait(true);

            // The dialog closed before the call, while the trigger was listed, so it gave focus back to the trigger's
            // actions button. The read after the call took the button away with the trigger's live row: focus goes on
            // to the heading, as the dialog's fallback sends it when the row has gone before the dialog closes.
            _focusHeading = !ListsLive(target);
        }

        StateHasChanged();
    }

    private async Task DeleteJobAsync()
    {
        TimelineJobRef? target = _jobActionTarget;
        _showDeleteJobConfirm = false;
        string? schedulerName = Scheduler.ActiveSchedulerName;
        if (target is not null && !string.IsNullOrWhiteSpace(schedulerName))
        {
            await Actions.DeleteJobAsync(schedulerName, target.Row.JobGroup, target.Row.JobName).ConfigureAwait(true);

            // As for an unscheduled trigger: the read after the call took the job's actions button away with its row.
            _focusHeading = !ListsLive(target);
        }

        StateHasChanged();
    }

    /// <summary>Whether the page lists the trigger with a live header, which is what draws its actions button.</summary>
    private bool ListsLive(TriggerActionTarget target) =>
        State.Sections
            .SelectMany(static section => section.Rows)
            .SelectMany(static row => row.Triggers)
            .Any(trigger => trigger.State is not null
                && string.Equals(trigger.Group, target.TriggerGroup, StringComparison.Ordinal)
                && string.Equals(trigger.Name, target.TriggerName, StringComparison.Ordinal));

    /// <summary>Whether the page lists the job as one that still exists, which is what draws its actions button.</summary>
    private bool ListsLive(TimelineJobRef target) =>
        State.Sections
            .SelectMany(static section => section.Rows)
            .Any(row => !row.JobMissing
                && string.Equals(row.JobGroup, target.Row.JobGroup, StringComparison.Ordinal)
                && string.Equals(row.JobName, target.Row.JobName, StringComparison.Ordinal));

    private string PauseDialogTitle => _pauseJob ? "Pause job" : "Pause trigger";

    private string PauseDialogMessage
    {
        get
        {
            if (_pauseJob && _jobActionTarget is { } job)
            {
                return $"Pause {DisplayValueHelper.FormatKey(job.Row.JobGroup, job.Row.JobName)}?";
            }

            if (_actionTarget is { } trigger)
            {
                return $"Pause {DisplayValueHelper.FormatKey(trigger.TriggerGroup, trigger.TriggerName)}?";
            }

            return string.Empty;
        }
    }

    private string DeleteJobDialogMessage =>
        _jobActionTarget is { } job
            ? $"Delete {DisplayValueHelper.FormatKey(job.Row.JobGroup, job.Row.JobName)}? This removes the job and its triggers and cannot be undone."
            : string.Empty;

    /// <summary>
    /// One second of the Jobs and Triggers refresh intervals, and the read of whichever is due.
    /// <see cref="AutoRefresh" /> stops the ticks while the tab is hidden.
    /// </summary>
    private async Task TickAsync()
    {
        _elapsedSinceJobsRefresh = AdvanceElapsed(_elapsedSinceJobsRefresh);
        _elapsedSinceTriggersRefresh = AdvanceElapsed(_elapsedSinceTriggersRefresh);

        bool jobsDue = _jobsRefreshInterval is TimeSpan jobsInterval
            && _elapsedSinceJobsRefresh >= jobsInterval;
        bool triggersDue = _triggersRefreshInterval is TimeSpan triggersInterval
            && _elapsedSinceTriggersRefresh >= triggersInterval;

        if (jobsDue)
        {
            await LoadTimelineAsync().ConfigureAwait(true);
            StateHasChanged();
        }
        else if (triggersDue)
        {
            await RefreshTriggersAsync().ConfigureAwait(true);
            StateHasChanged();
        }
    }

    /// <summary>
    /// The tab is shown again: whichever refresh is on reads now rather than when its interval next comes
    /// round. A refresh set to Off still reads nothing.
    /// </summary>
    private Task ResumeAsync()
    {
        _elapsedSinceJobsRefresh = TimeSpan.FromDays(1);
        _elapsedSinceTriggersRefresh = TimeSpan.FromDays(1);
        return TickAsync();
    }

    private async Task LoadRefreshPreferencesAsync()
    {
        try
        {
            string? rawJobs = await JsRuntime.InvokeAsync<string?>("quartzDashboardPrefs.get", new object?[] { JobsRefreshStorageKey }).ConfigureAwait(true);
            string? rawTriggers = await JsRuntime.InvokeAsync<string?>("quartzDashboardPrefs.get", new object?[] { TriggersRefreshStorageKey }).ConfigureAwait(true);
            ApplyRefreshPreferences(rawJobs, rawTriggers);
            _refreshPrefsReady = true;
            StateHasChanged();
        }
        catch (JSException)
        {
            _refreshPrefsReady = true;
        }
        catch (InvalidOperationException)
        {
            _refreshPrefsReady = true;
        }
    }

    private async Task EnsureCollapsedPreferencesLoadedAsync()
    {
        if (_collapsedPrefsReady)
        {
            return;
        }

        if (JsRuntime is IJSInProcessRuntime runtime)
        {
            try
            {
                string? rawGroups = runtime.Invoke<string?>("quartzDashboardPrefs.get", CollapsedGroupsStorageKey);
                string? rawJobs = runtime.Invoke<string?>("quartzDashboardPrefs.get", CollapsedJobsStorageKey);
                State.ApplyCollapsedPreferences(rawGroups, rawJobs);
                _collapsedPrefsReady = true;
                return;
            }
            catch (JSException)
            {
                _collapsedPrefsReady = true;
                return;
            }
            catch (InvalidOperationException)
            {
            }
        }

        try
        {
            string? rawGroups = await JsRuntime.InvokeAsync<string?>("quartzDashboardPrefs.get", new object?[] { CollapsedGroupsStorageKey }).ConfigureAwait(true);
            string? rawJobs = await JsRuntime.InvokeAsync<string?>("quartzDashboardPrefs.get", new object?[] { CollapsedJobsStorageKey }).ConfigureAwait(true);
            State.ApplyCollapsedPreferences(rawGroups, rawJobs);
            _collapsedPrefsReady = true;
        }
        catch (JSException)
        {
            _collapsedPrefsReady = true;
        }
        catch (InvalidOperationException)
        {
        }
    }

    private async Task PersistCollapsedPreferencesAsync()
    {
        try
        {
            string groupsPayload = JsonSerializer.Serialize(
                State.CollapsedGroups.OrderBy(static group => group, StringComparer.OrdinalIgnoreCase).ToArray());
            string jobsPayload = TimelineState.FormatCollapsedJobs(State.CollapsedJobs);
            await JsRuntime.InvokeVoidAsync("quartzDashboardPrefs.set", new object?[] { CollapsedGroupsStorageKey, groupsPayload }).ConfigureAwait(true);
            await JsRuntime.InvokeVoidAsync("quartzDashboardPrefs.set", new object?[] { CollapsedJobsStorageKey, jobsPayload }).ConfigureAwait(true);
        }
        catch (JSException)
        {
        }
        catch (InvalidOperationException)
        {
        }
    }

    private void ApplyRefreshPreferences(string? rawJobs, string? rawTriggers)
    {
        if (!string.IsNullOrWhiteSpace(rawJobs) && TimelineService.ParseJobsRefreshInterval(rawJobs) is { } jobsInterval)
        {
            _jobsRefreshKey = rawJobs.Trim();
            _jobsRefreshInterval = jobsInterval == TimeSpan.Zero ? null : jobsInterval;
        }
        else if (rawJobs is "Off" or "off")
        {
            _jobsRefreshKey = "Off";
            _jobsRefreshInterval = null;
        }
        else if (!string.IsNullOrWhiteSpace(rawJobs))
        {
            _jobsRefreshKey = TimelineService.DefaultJobsRefreshKey;
            _jobsRefreshInterval = TimelineService.ParseJobsRefreshInterval(TimelineService.DefaultJobsRefreshKey);
        }

        if (!string.IsNullOrWhiteSpace(rawTriggers) && TimelineService.ParseTriggersRefreshInterval(rawTriggers) is { } triggersInterval)
        {
            // Coerce old "1s" stored key to the new minimum floor "5s".
            string trimmedTriggers = rawTriggers.Trim();
            _triggersRefreshKey = string.Equals(trimmedTriggers, "1s", StringComparison.OrdinalIgnoreCase)
                ? TimelineService.DefaultTriggersRefreshKey
                : trimmedTriggers;
            _triggersRefreshInterval = triggersInterval == TimeSpan.Zero ? null : triggersInterval;
        }
        else if (rawTriggers is "Off" or "off")
        {
            _triggersRefreshKey = "Off";
            _triggersRefreshInterval = null;
        }
        else if (!string.IsNullOrWhiteSpace(rawTriggers))
        {
            _triggersRefreshKey = TimelineService.DefaultTriggersRefreshKey;
            _triggersRefreshInterval = TimelineService.ParseTriggersRefreshInterval(TimelineService.DefaultTriggersRefreshKey);
        }
    }

    private async Task LoadTimelineAsync()
    {
        string? schedulerName = Scheduler.ActiveSchedulerName;
        if (!string.IsNullOrWhiteSpace(schedulerName))
        {
            // The token the state took when the page made it: this runs after the callers' own awaits, and the
            // page's source is disposed when it leaves.
            await Authorization.LoadOperations(schedulerName, State.CancellationToken).ConfigureAwait(true);
            if (!string.Equals(_historyScopeLoadedFor, schedulerName, StringComparison.OrdinalIgnoreCase))
            {
                _thisNodeOnly = await HistoryScope.IsThisNodeOnly(Api, schedulerName, State.CancellationToken).ConfigureAwait(true);
                _historyScopeLoadedFor = schedulerName;
            }
        }

        await State.LoadTimelineAsync(schedulerName, FormatInstant, FormatTick).ConfigureAwait(true);
        _elapsedSinceJobsRefresh = TimeSpan.Zero;
        _elapsedSinceTriggersRefresh = TimeSpan.Zero;
    }

    private async Task RefreshTriggersAsync()
    {
        await State.RefreshTriggersAsync(Scheduler.ActiveSchedulerName, FormatInstant, FormatTick).ConfigureAwait(true);
        _elapsedSinceTriggersRefresh = TimeSpan.Zero;
    }

    private string FormatInstant(DateTimeOffset instant) => Scheduler.FormatInSelectedTimeZone(instant, "HH:mm");

    private string FormatTick(DateTimeOffset instant, string format) => Scheduler.FormatInSelectedTimeZone(instant, format);

    private static string BuildTimelineAddress(TimelineWindow window, string groupFilter, int page, int pageSize, TimeSpan panOffset)
    {
        int panSeconds = (int) Math.Round(panOffset.TotalSeconds);
        string? group = string.IsNullOrWhiteSpace(groupFilter) ? null : groupFilter.Trim();
        return DashboardLink.TimelineAddress(
            window.Key,
            group,
            page > 1 ? page : null,
            pageSize == TimelineService.DefaultPageSize ? null : pageSize,
            panSeconds > 0 ? panSeconds : null);
    }

    private string WithTimelineOrigin(string path)
    {
        string timeline = BuildTimelineAddress(State.Window, State.GroupFilter, State.CurrentPage, State.PageSize, State.PanOffset);
        int queryIndex = timeline.IndexOf('?');
        string timelineQuery = queryIndex >= 0 ? timeline[(queryIndex + 1)..] : string.Empty;
        string origin = path + "?from=timeline";
        return timelineQuery.Length == 0 ? origin : origin + "&" + timelineQuery;
    }

    private static TimeSpan AdvanceElapsed(TimeSpan elapsed)
    {
        if (elapsed >= TimeSpan.FromDays(1))
        {
            return TimeSpan.FromDays(1);
        }

        return elapsed + TimeSpan.FromSeconds(1);
    }

    private static bool PathsEqual(string left, string right)
    {
        int leftQueryIndex = left.IndexOf('?');
        int rightQueryIndex = right.IndexOf('?');
        ReadOnlySpan<char> leftPath = leftQueryIndex >= 0 ? left.AsSpan(0, leftQueryIndex) : left.AsSpan();
        ReadOnlySpan<char> rightPath = rightQueryIndex >= 0 ? right.AsSpan(0, rightQueryIndex) : right.AsSpan();
        ReadOnlySpan<char> leftQuery = leftQueryIndex >= 0 ? left.AsSpan(leftQueryIndex) : default;
        ReadOnlySpan<char> rightQuery = rightQueryIndex >= 0 ? right.AsSpan(rightQueryIndex) : default;

        return leftPath.Equals(rightPath, StringComparison.OrdinalIgnoreCase)
            && leftQuery.SequenceEqual(rightQuery);
    }

    private static bool SameTrigger(TriggerActionTarget target, TimelineRow row, TimelineTriggerRow trigger) =>
        string.Equals(target.JobGroup, row.JobGroup, StringComparison.Ordinal)
        && string.Equals(target.JobName, row.JobName, StringComparison.Ordinal)
        && string.Equals(target.TriggerGroup, trigger.Group, StringComparison.Ordinal)
        && string.Equals(target.TriggerName, trigger.Name, StringComparison.Ordinal);

    private sealed record TriggerActionTarget(string JobGroup, string JobName, string TriggerGroup, string TriggerName)
    {
        public static TriggerActionTarget From(TimelineRow row, TimelineTriggerRow trigger) =>
            new(row.JobGroup, row.JobName, trigger.Group, trigger.Name);
    }
}
