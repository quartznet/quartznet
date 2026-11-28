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

// Icon artwork from Lucide (https://lucide.dev), lucide-static 1.83.0: ISC License, Copyright (c) 2026 Lucide Icons
// and Contributors; some icons derive from Feather, MIT License, Copyright (c) 2013-present Cole Bemis. Only the
// icons below are vendored, as path data compiled into the assembly and served from no CDN. Both licence texts are
// in THIRD-PARTY-NOTICES.txt beside this project, which the package carries at its root.

using System.Collections.Frozen;

using Microsoft.AspNetCore.Components;

namespace Quartz.Dashboard.Components.Shared;

/// <summary>
/// The inner markup of each icon <see cref="DashboardIcon" /> draws, by its Lucide name: every element of a
/// 24 x 24 outline icon, stroked in the current text colour by the <c>svg</c> around it.
/// </summary>
internal static class DashboardIcons
{
    private static readonly FrozenDictionary<string, MarkupString> icons = new Dictionary<string, MarkupString>(StringComparer.Ordinal)
    {
        // Nav: Dashboard
        ["layout-dashboard"] = new("""<rect width="7" height="9" x="3" y="3" rx="1"/><rect width="7" height="5" x="14" y="3" rx="1"/><rect width="7" height="9" x="14" y="12" rx="1"/><rect width="7" height="5" x="3" y="16" rx="1"/>"""),
        // Nav: Jobs; stat: Total jobs
        ["package"] = new("""<path d="M11 21.73a2 2 0 0 0 2 0l7-4A2 2 0 0 0 21 16V8a2 2 0 0 0-1-1.73l-7-4a2 2 0 0 0-2 0l-7 4A2 2 0 0 0 3 8v8a2 2 0 0 0 1 1.73z"/><path d="M12 22V12"/><polyline points="3.29 7 12 12 20.71 7"/><path d="m7.5 4.27 9 5.15"/>"""),
        // Nav: Triggers; stat: Total triggers
        ["zap"] = new("""<path d="M15.914 4a1.5 1.5 0 00-2.474-1.561l-9 9A1.5 1.5 0 005.5 14h4.002a.5.5 0 01.471.666L8.086 20a1.5 1.5 0 002.475 1.56l9-9A1.5 1.5 0 0018.5 10h-3.997a.5.5 0 01-.472-.667z"/>"""),
        // Nav: Calendars
        ["calendar-days"] = new("""<path d="M8 2v3"/><path d="M16 2v3"/><rect x="3" y="3" width="18" height="18" rx="2"/><path d="M3 9h18"/><path d="M8 13h.01"/><path d="M12 13h.01"/><path d="M16 13h.01"/><path d="M8 17h.01"/><path d="M12 17h.01"/><path d="M16 17h.01"/>"""),
        // Nav: Executing; stat: Currently executing; Resume all
        ["circle-play"] = new("""<path d="M9 9.003a1 1 0 0 1 1.517-.859l4.997 2.997a1 1 0 0 1 0 1.718l-4.997 2.997A1 1 0 0 1 9 14.996z"/><circle cx="12" cy="12" r="10"/>"""),
        // Nav: Schedulers
        ["server"] = new("""<rect width="20" height="8" x="2" y="2" rx="2" ry="2"/><rect width="20" height="8" x="2" y="14" rx="2" ry="2"/><line x1="6" x2="6.01" y1="6" y2="6"/><line x1="6" x2="6.01" y1="18" y2="18"/>"""),
        // Nav: Cluster; stat: Nodes
        ["network"] = new("""<rect x="16" y="16" width="6" height="6" rx="1"/><rect x="2" y="16" width="6" height="6" rx="1"/><rect x="9" y="2" width="6" height="6" rx="1"/><path d="M5 16v-3a1 1 0 0 1 1-1h12a1 1 0 0 1 1 1v3"/><path d="M12 12V8"/>"""),
        // Nav: History
        ["history"] = new("""<path d="M3 12a9 9 0 1 0 9-9 9.75 9.75 0 0 0-6.74 2.74L3 8"/><path d="M3 3v5h5"/><path d="M12 7v5l4 2"/>"""),
        // Nav: Timeline
        ["chart-gantt"] = new("""<path d="M10 6h8"/><path d="M12 16h6"/><path d="M3 3v16a2 2 0 0 0 2 2h16"/><path d="M8 11h7"/>"""),
        // Nav: Agenda
        ["calendar-clock"] = new("""<path d="M16 2v3"/><path d="M17 15.5v1.7l1 .625"/><path d="M21 8.936V5a2 2 0 00-2-2H5a2 2 0 00-2 2v14a2 2 0 002 2h3.935"/><path d="M3 9h9.873"/><path d="M8 2v3"/><circle cx="17" cy="17" r="5"/>"""),
        // Nav: Live Logs
        ["radio"] = new("""<path d="M16.247 7.761a6 6 0 0 1 0 8.478"/><path d="M19.075 4.933a10 10 0 0 1 0 14.134"/><path d="M4.925 19.067a10 10 0 0 1 0-14.134"/><path d="M7.753 16.239a6 6 0 0 1 0-8.478"/><circle cx="12" cy="12" r="2"/>"""),
        // Nav: Action Log
        ["scroll-text"] = new("""<path d="M15 12h-5"/><path d="M15 8h-5"/><path d="M19 17V5a2 2 0 0 0-2-2H4"/><path d="M8 21h12a2 2 0 0 0 2-2v-1a1 1 0 0 0-1-1H11a1 1 0 0 0-1 1v1a2 2 0 1 1-4 0V5a2 2 0 1 0-4 0v2a1 1 0 0 0 1 1h3"/>"""),
        // Collapse navigation
        ["panel-left-close"] = new("""<rect width="18" height="18" x="3" y="3" rx="2"/><path d="M9 3v18"/><path d="m16 15-3-3 3-3"/>"""),
        // Expand navigation
        ["panel-left-open"] = new("""<rect width="18" height="18" x="3" y="3" rx="2"/><path d="M9 3v18"/><path d="m14 9 3 3-3 3"/>"""),
        // Stat: Error triggers, Failed; warning alert and toast
        ["triangle-alert"] = new("""<path d="m21.73 18-8-14a2 2 0 0 0-3.48 0l-8 14A2 2 0 0 0 4 21h16a2 2 0 0 0 1.73-3"/><path d="M12 9v4"/><path d="M12 17h.01"/>"""),
        // Stat: Paused groups
        ["pause"] = new("""<rect x="14" y="3" width="5" height="18" rx="1"/><rect x="5" y="3" width="5" height="18" rx="1"/>"""),
        // Stat: Misfires
        ["alarm-clock-off"] = new("""<path d="M6.87 6.87a8 8 0 1 0 11.26 11.26"/><path d="M19.9 14.25a8 8 0 0 0-9.15-9.15"/><path d="m22 6-3-3"/><path d="M6.26 18.67 4 21"/><path d="m2 2 20 20"/><path d="M4 4 2 6"/>"""),
        // Stat: Runs
        ["chart-column"] = new("""<path d="M3 3v16a2 2 0 0 0 2 2h16"/><path d="M18 17V9"/><path d="M13 17V5"/><path d="M8 17v-3"/>"""),
        // Stat: Success rate; success toast
        ["circle-check"] = new("""<circle cx="12" cy="12" r="10"/><path d="m16 9-5.5 5.5L8 12"/>"""),
        // Stat: Longest run, Avg duration
        ["timer"] = new("""<line x1="10" x2="14" y1="2" y2="2"/><line x1="12" x2="15" y1="14" y2="11"/><circle cx="12" cy="14" r="8"/>"""),
        // Stat: P95 duration
        ["trending-up"] = new("""<path d="M16 7h6v6"/><path d="m22 7-8.5 8.5-5-5L2 17"/>"""),
        // Error alert and toast
        ["circle-alert"] = new("""<circle cx="12" cy="12" r="10"/><line x1="12" x2="12" y1="8" y2="12"/><line x1="12" x2="12.01" y1="16" y2="16"/>"""),
        // Info toast
        ["info"] = new("""<circle cx="12" cy="12" r="10"/><path d="M12 16v-4"/><path d="M12 8h.01"/>"""),
        // Dismiss a toast
        ["x"] = new("""<path d="M18 6 6 18"/><path d="m6 6 12 12"/>"""),
        // Copy a key
        ["copy"] = new("""<rect width="14" height="14" x="8" y="8" rx="2" ry="2"/><path d="M4 16c-1.1 0-2-.9-2-2V4c0-1.1.9-2 2-2h10c1.1 0 2 .9 2 2"/>"""),
        // A key copied
        ["check"] = new("""<path d="M20 6 9 17l-5-5"/>"""),
        // Refresh
        ["refresh-cw"] = new("""<path d="M3 12a9 9 0 0 1 9-9 9.75 9.75 0 0 1 6.74 2.74L21 8"/><path d="M21 3v5h-5"/><path d="M21 12a9 9 0 0 1-9 9 9.75 9.75 0 0 1-6.74-2.74L3 16"/><path d="M8 16H3v5"/>"""),
        // Start
        ["play"] = new("""<path d="M5 5a2 2 0 0 1 3.008-1.728l11.997 6.998a2 2 0 0 1 .003 3.458l-12 7A2 2 0 0 1 5 19z"/>"""),
        // Standby
        ["moon"] = new("""<path d="M20.985 12.486a9 9 0 1 1-9.473-9.472c.405-.022.617.46.402.803a6 6 0 0 0 8.268 8.268c.344-.215.825-.004.803.401"/>"""),
        // Pause all
        ["circle-pause"] = new("""<circle cx="12" cy="12" r="10"/><line x1="10" x2="10" y1="15" y2="9"/><line x1="14" x2="14" y1="15" y2="9"/>"""),
        // Shutdown
        ["power"] = new("""<path d="M12 2v10"/><path d="M18.4 6.6a9 9 0 1 1-12.77.04"/>"""),
        // Timeline: an open section, an actions menu
        ["chevron-down"] = new("""<path d="m6 9 6 6 6-6"/>"""),
        // Timeline: a closed section
        ["chevron-right"] = new("""<path d="m9 18 6-6-6-6"/>"""),
        // Header: the display settings (time zone and theme) where the header is too narrow for them
        ["settings"] = new("""<path d="M9.671 4.136a2.34 2.34 0 0 1 4.659 0 2.34 2.34 0 0 0 3.319 1.915 2.34 2.34 0 0 1 2.33 4.033 2.34 2.34 0 0 0 0 3.831 2.34 2.34 0 0 1-2.33 4.033 2.34 2.34 0 0 0-3.319 1.915 2.34 2.34 0 0 1-4.659 0 2.34 2.34 0 0 0-3.32-1.915 2.34 2.34 0 0 1-2.33-4.033 2.34 2.34 0 0 0 0-3.831A2.34 2.34 0 0 1 6.35 6.051a2.34 2.34 0 0 0 3.319-1.915"/><circle cx="12" cy="12" r="3"/>"""),
        // Filter card: More filters
        ["sliders-horizontal"] = new("""<path d="M10 5H3"/><path d="M12 19H3"/><path d="M14 3v4"/><path d="M16 17v4"/><path d="M21 12h-9"/><path d="M21 19h-5"/><path d="M21 5h-7"/><path d="M8 10v4"/><path d="M8 12H3"/>"""),
        // Empty state: nothing recorded or running yet
        ["inbox"] = new("""<polyline points="22 12 16 12 14 15 10 15 8 12 2 12"/><path d="M5.45 5.11 2 12v6a2 2 0 0 0 2 2h16a2 2 0 0 0 2-2v-6l-3.45-6.89A2 2 0 0 0 16.76 4H7.24a2 2 0 0 0-1.79 1.11z"/>"""),
        // Empty state: a filter that matched nothing
        ["search-x"] = new("""<path d="m13.5 8.5-5 5"/><path d="m8.5 8.5 5 5"/><circle cx="11" cy="11" r="8"/><path d="m21 21-4.3-4.3"/>"""),
        // A detail page's way back
        ["arrow-left"] = new("""<path d="m12 19-7-7 7-7"/><path d="M19 12H5"/>"""),
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>The names of the icons there are.</summary>
    public static IEnumerable<string> Names => icons.Keys;

    /// <summary>
    /// The markup of the icon called <paramref name="name" />, or nothing for a name there is no icon of: a mistyped
    /// name draws an empty square rather than failing the page.
    /// </summary>
    public static MarkupString Body(string name) => icons.TryGetValue(name, out MarkupString markup) ? markup : default;
}
