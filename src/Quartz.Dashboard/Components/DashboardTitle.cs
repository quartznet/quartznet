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

namespace Quartz.Dashboard.Components;

/// <summary>
/// What the dashboard calls itself and the application it is part of: the browser tab's title and the sidebar's way back.
/// </summary>
internal static class DashboardTitle
{
    private const string Product = "Quartz.NET";

    /// <summary>
    /// The browser tab's title: the page first, so a narrow tab still shows it, then the product, then
    /// <see cref="QuartzDashboardOptions.ApplicationName" /> when one is set. With no page, the product alone, then the
    /// application.
    /// </summary>
    internal static string Tab(string? page, QuartzDashboardOptions options)
    {
        string title = string.IsNullOrWhiteSpace(page) ? Product : page + " · " + Product;
        string? application = options.ApplicationName?.Trim();
        return string.IsNullOrEmpty(application) ? title : title + " · " + application;
    }

    /// <summary>
    /// A detail page's name in the tab: the thing it shows first, as the page displays its key, then the kind of thing,
    /// <c>reports.nightly · Job</c>; the kind alone while there is no thing to name.
    /// </summary>
    internal static string Detail(string? thing, string kind)
    {
        return string.IsNullOrWhiteSpace(thing) ? kind : thing + " · " + kind;
    }

    /// <summary>The words of the sidebar's way back: "Back to Fueling admin", or "Back to application" with no name.</summary>
    internal static string Back(QuartzDashboardOptions options)
    {
        string? application = options.ApplicationName?.Trim();
        return "Back to " + (string.IsNullOrEmpty(application) ? "application" : application);
    }
}
