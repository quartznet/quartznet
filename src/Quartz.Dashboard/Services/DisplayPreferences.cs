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

namespace Quartz.Dashboard.Services;

/// <summary>
/// How the dashboard looks for this browser: the theme, the time zone times are shown in, whether the navigation
/// is folded to its icon rail, and whether the History page's chart and its ranking of jobs are open.
/// </summary>
/// <remarks>
/// The layout carries these from the prerender into the circuit as persisted component state, so the circuit's first
/// render is the page the browser already shows.
/// </remarks>
internal sealed record DisplayPreferences(string Theme, string TimeZoneId, bool SidebarCollapsed, bool HistoryChartOpen = false, bool HistoryJobsOpen = false);
