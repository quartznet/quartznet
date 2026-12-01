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

using System.Globalization;

using Microsoft.AspNetCore.Components;

namespace Quartz.Dashboard.Components;

/// <summary>
/// Builds dashboard link URLs relative to the application base URI so they honor the configured
/// <see cref="QuartzDashboardOptions.DashboardPath"/> and any path base set by the host or a
/// reverse proxy (relative URLs resolve against the rendered &lt;base href&gt;), and navigates to
/// dashboard locations by absolute URIs (see <see cref="ToAbsolute"/>).
/// </summary>
internal static class DashboardLink
{
    /// <summary>
    /// The Timeline, with whichever of its view parameters were carried here, so Back restores the window
    /// the visitor left rather than the default one.
    /// </summary>
    internal static string Timeline(
        QuartzDashboardOptions options,
        string? window,
        string? group,
        int? page,
        int? pageSize,
        int? panSeconds)
    {
        return To(options, TimelineAddress(window, group, page, pageSize, panSeconds));
    }

    /// <summary>The sub-path of <see cref="Timeline"/>, which the Timeline writes as its own address.</summary>
    internal static string TimelineAddress(
        string? window,
        string? group,
        int? page,
        int? pageSize,
        int? panSeconds)
    {
        List<string> query = [];
        if (!string.IsNullOrWhiteSpace(window))
        {
            query.Add("window=" + Uri.EscapeDataString(window));
        }

        if (!string.IsNullOrWhiteSpace(group))
        {
            query.Add("group=" + Uri.EscapeDataString(group));
        }

        if (panSeconds is int pan && pan > 0)
        {
            query.Add("pan=" + pan.ToString(CultureInfo.InvariantCulture));
        }

        if (page is int pageNumber && pageNumber > 1)
        {
            query.Add("page=" + pageNumber.ToString(CultureInfo.InvariantCulture));
        }

        if (pageSize is int size && size > 0)
        {
            query.Add("pageSize=" + size.ToString(CultureInfo.InvariantCulture));
        }

        return query.Count == 0 ? "timeline" : "timeline?" + string.Join('&', query);
    }

    internal static string To(QuartzDashboardOptions options, string subPath)
    {
        if (options.HasCustomDashboardPath)
        {
            // QuartzDashboardApp renders a dashboard-rooted <base href> in custom-path mode (a custom
            // path implies standalone hosting), so links are relative to the dashboard root itself;
            // an empty href resolves to the base URI (RFC 3986 §5.4)
            return subPath;
        }

        string root = options.TrimmedDashboardPath.TrimStart('/');
        return subPath.Length == 0 ? root : root + "/" + subPath;
    }

    /// <summary>
    /// Where the sidebar's "Back to …" link goes: <see cref="QuartzDashboardOptions.ApplicationPath" /> under the
    /// application's path base when it is a path, as given when it is an absolute URL, and <see langword="null" /> when
    /// none is configured.
    /// </summary>
    /// <remarks>
    /// Rooted at the application, not relative to the rendered &lt;base href&gt;, which is the dashboard root in
    /// custom-path mode. The path base is the base URI's path in either of its shapes: the dashboard root on a
    /// custom-path circuit has the dashboard path taken off it.
    /// </remarks>
    internal static string? ToApplication(string baseUri, QuartzDashboardOptions options)
    {
        string? configured = options.ApplicationPath?.Trim();
        if (string.IsNullOrEmpty(configured))
        {
            return null;
        }

        if (configured[0] != '/')
        {
            // An absolute http or https URL: startup validation refuses anything else
            return configured;
        }

        string pathBase = GetAbsolutePath(baseUri).TrimEnd('/');
        if (IsDashboardRoot(baseUri, options))
        {
            pathBase = pathBase[..^options.EscapedDashboardPath.Length];
        }

        return pathBase + configured;
    }

    /// <summary>
    /// The History page narrowed to one trigger exactly, by the <c>triggerGroup</c> and <c>triggerName</c>
    /// parameters: the <c>trigger</c> text filter would also list <c>nightly-2</c> for <c>nightly</c>.
    /// </summary>
    internal static string HistoryOfTrigger(QuartzDashboardOptions options, string group, string name)
    {
        return To(options, "history?triggerGroup=" + Uri.EscapeDataString(group) + "&triggerName=" + Uri.EscapeDataString(name));
    }

    /// <summary>
    /// The History page narrowed to the failures of one exception type, by its full name: the filter matches it
    /// exactly, so a page that shows the short name links with the whole one.
    /// </summary>
    internal static string HistoryOfExceptionType(QuartzDashboardOptions options, string exceptionType)
    {
        return To(options, "history?exceptionType=" + Uri.EscapeDataString(exceptionType));
    }

    /// <summary>
    /// Converts an absolute URI into a path relative to the dashboard root ("" for the root itself,
    /// no leading slash, query string and fragment stripped), or <see langword="null"/> when the URI
    /// is not a dashboard location. Handles both base URI shapes; see <see cref="IsDashboardRoot"/>.
    /// </summary>
    internal static string? ToDashboardRelativePath(string uri, string baseUri, QuartzDashboardOptions options)
    {
        string? address = ToDashboardRelativeAddress(uri, baseUri, options);
        return address is null ? null : StripQueryAndFragment(address);
    }

    /// <summary>
    /// Converts an absolute URI into the address a page writes for itself: the path from the dashboard root, without
    /// its leading or trailing slash, then the query string; the fragment is dropped. <see langword="null"/> when the
    /// URI is not a dashboard location. It is the sub-path <see cref="To"/> and <see cref="ToAbsolute"/> take, without
    /// the <c>quartz/</c> prefix in default-path mode, in either base URI shape.
    /// </summary>
    internal static string? ToDashboardRelativeAddress(string uri, string baseUri, QuartzDashboardOptions options)
    {
        string? relative = ToBaseRelative(uri, baseUri);
        if (relative is null)
        {
            return null;
        }

        int fragmentIndex = relative.IndexOf('#');
        if (fragmentIndex >= 0)
        {
            relative = relative.Substring(0, fragmentIndex);
        }

        int queryIndex = relative.IndexOf('?');
        string path = (queryIndex >= 0 ? relative.Substring(0, queryIndex) : relative).Trim('/');
        string query = queryIndex >= 0 ? relative.Substring(queryIndex) : string.Empty;

        // A base URI that is the dashboard root leaves a dashboard-rooted path, which must not be prefix-stripped: a
        // dashboard path whose name collides with a page route (e.g. "/jobs") would otherwise be misresolved. Any
        // other base URI is the application path base, whose relative path carries the dashboard path prefix; a
        // path-base-rooted URI without the prefix (e.g. the application root itself) is not a dashboard location.
        if (!IsDashboardRoot(baseUri, options) && !TryStripDashboardPrefix(path, options, out path))
        {
            return null;
        }

        return path + query;
    }

    /// <summary>
    /// The absolute URI of a dashboard location, from the base URI of a <see cref="NavigationManager"/> and the
    /// sub-path <see cref="To"/> takes. Every navigation to a dashboard location uses it rather than <see cref="To"/>,
    /// whose result is relative to the rendered &lt;base href&gt;: in custom-path mode that is the dashboard root,
    /// while <see cref="NavigationManager"/> resolves against its own base URI, which is the dashboard root on the
    /// interactive circuit but the application path base during the static prerender (#4500).
    /// </summary>
    internal static string ToAbsolute(string baseUri, QuartzDashboardOptions options, string subPath)
    {
        if (IsDashboardRoot(baseUri, options))
        {
            return baseUri + subPath;
        }

        // The base URI is the application path base, so the dashboard root is under it, as To builds it in
        // default-path mode
        string root = baseUri + options.EscapedDashboardPath.TrimStart('/');
        return subPath.Length == 0 ? root : root + "/" + subPath;
    }

    /// <summary>
    /// The address the browser is on, as <see cref="ToDashboardRelativeAddress"/> gives it, or <see langword="null"/>
    /// outside the dashboard.
    /// </summary>
    internal static string? CurrentAddress(NavigationManager navigation, QuartzDashboardOptions options)
    {
        return ToDashboardRelativeAddress(navigation.Uri, navigation.BaseUri, options);
    }

    /// <summary>Opens a dashboard location, given as the sub-path <see cref="To"/> takes.</summary>
    internal static void NavigateTo(NavigationManager navigation, QuartzDashboardOptions options, string subPath)
    {
        navigation.NavigateTo(ToAbsolute(navigation.BaseUri, options, subPath));
    }

    /// <summary>
    /// Writes a page's state into the address bar: replaces the history entry with <paramref name="address"/>, the
    /// sub-path <see cref="To"/> takes, unless the browser's address already says it: compared by
    /// <paramref name="sameAddress"/> when a page has its own comparison, ordinally otherwise. Returns whether it
    /// navigated.
    /// </summary>
    internal static bool ReplaceAddress(
        NavigationManager navigation,
        QuartzDashboardOptions options,
        string address,
        Func<string, string, bool>? sameAddress = null)
    {
        string? current = CurrentAddress(navigation, options);
        if (current is not null
            && (sameAddress is null ? string.Equals(address, current, StringComparison.Ordinal) : sameAddress(address, current)))
        {
            return false;
        }

        navigation.NavigateTo(ToAbsolute(navigation.BaseUri, options, address), replace: true);
        return true;
    }

    /// <summary>
    /// Which of its two shapes a base URI has. In standalone custom-path mode it is the dashboard root itself on the
    /// interactive circuit (the rendered dashboard-rooted &lt;base href&gt;), and the application path base during
    /// static server-side rendering. In default-path mode it is always the application path base, as it is in a host
    /// that integrates the dashboard into its own Blazor app.
    /// </summary>
    /// <remarks>
    /// The comparison is against the base URI's PATH (not the whole absolute URI, whose host name could otherwise
    /// spuriously match the dashboard path) in its percent-encoded form (browsers emit encoded URIs); the leading slash
    /// keeps the EndsWith segment-aligned.
    /// </remarks>
    private static bool IsDashboardRoot(string baseUri, QuartzDashboardOptions options)
    {
        return options.HasCustomDashboardPath
            && GetAbsolutePath(baseUri).TrimEnd('/').EndsWith(options.EscapedDashboardPath, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Strips the dashboard path prefix from an already-normalized base-relative path. Returns
    /// <see langword="true"/> with <paramref name="stripped"/> set to the remaining leaf ("" for the
    /// dashboard root) when the path is under the dashboard root, otherwise <see langword="false"/>.
    /// The comparison uses the percent-encoded dashboard path, matching browser-emitted URIs.
    /// </summary>
    internal static bool TryStripDashboardPrefix(string normalizedPath, QuartzDashboardOptions options, out string stripped)
    {
        string dashboardRoot = options.EscapedDashboardPath.TrimStart('/');
        if (normalizedPath.Equals(dashboardRoot, StringComparison.OrdinalIgnoreCase))
        {
            stripped = string.Empty;
            return true;
        }

        if (normalizedPath.StartsWith(dashboardRoot + "/", StringComparison.OrdinalIgnoreCase))
        {
            stripped = normalizedPath.Substring(dashboardRoot.Length + 1);
            return true;
        }

        stripped = normalizedPath;
        return false;
    }

    private static string GetAbsolutePath(string baseUri)
    {
        return Uri.TryCreate(baseUri, UriKind.Absolute, out Uri? parsed) ? parsed.AbsolutePath : baseUri;
    }

    /// <summary>
    /// Returns the base-relative part of an absolute URI, or <see langword="null"/> when the URI
    /// lies outside the base URI space. Matches the application base URI case-insensitively so it
    /// does not throw on casing differences the way <c>NavigationManager.ToBaseRelativePath</c> does.
    /// </summary>
    private static string? ToBaseRelative(string uri, string baseUri)
    {
        if (uri.StartsWith(baseUri, StringComparison.OrdinalIgnoreCase))
        {
            return uri.Substring(baseUri.Length);
        }

        // Mirror NavigationManager.ToBaseRelativePath's special case: the document URL may equal
        // the base URI without its trailing slash (e.g. "/my-api/quartz" with base "/my-api/quartz/");
        // its query string and fragment, if any, are what is left
        string withoutQuery = StripQueryAndFragment(uri);
        if (string.Concat(withoutQuery, "/").Equals(baseUri, StringComparison.OrdinalIgnoreCase))
        {
            return uri.Substring(withoutQuery.Length);
        }

        return null;
    }

    /// <summary>
    /// Normalizes a base-relative path for matching and comparisons: strips the query string
    /// and fragment and trims surrounding slashes. Shared by route matching and the
    /// navigation menu so both normalize URLs identically.
    /// </summary>
    internal static string NormalizeRelativePath(string relativePath)
    {
        return StripQueryAndFragment(relativePath).Trim('/');
    }

    private static string StripQueryAndFragment(string uriOrPath)
    {
        int delimiterIndex = uriOrPath.IndexOfAny(['?', '#']);
        return delimiterIndex >= 0 ? uriOrPath.Substring(0, delimiterIndex) : uriOrPath;
    }
}
