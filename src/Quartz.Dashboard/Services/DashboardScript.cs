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

using System.Diagnostics.CodeAnalysis;

using Microsoft.JSInterop;

namespace Quartz.Dashboard.Services;

/// <summary>
/// The dashboard's browser helpers, <c>wwwroot/js/dashboard.js</c>, and the one way its components call them: the
/// circuit's first call imports the script, and every call waits until it has loaded.
/// </summary>
/// <remarks>
/// <para>
/// The package ships no Blazor JS initializer (#4553). Blazor imports the initializers of every referenced Razor
/// class library into every Blazor app in the process, so the dashboard's ran on every page of the host's own app, and
/// another app mounted at a sub-path asked for it under its own path, where nothing serves it; the import failed, and a
/// failed initializer stops <c>Blazor.start</c>. A script tag in the dashboard's own document would miss a host that
/// maps the dashboard into its own Blazor app, <c>MapQuartzDashboard(blazor)</c>, whose document is the host's.
/// Imported from here, the script loads in either mode, and only on the dashboard's pages.
/// </para>
/// <para>
/// <see cref="Path" /> is relative to the document's base, which Blazor resolves an import against: the host's base
/// when the dashboard is integrated or at its default path, and the dashboard's own under a custom path, where the
/// dashboard serves its assets. The script defines the <c>window.quartzDashboard*</c> objects that the identifiers
/// name.
/// </para>
/// <para>
/// A failed import, a 404 or a dropped connection, fails the call that waited for it with a <see cref="JSException" />,
/// which every caller catches: the page goes on without that helper, as it does in a browser where the helper cannot
/// work. The next call imports again, though a browser may answer it with the failure it keeps for the page. Once the
/// script has loaded, a call is sent at once, with nothing to wait for, so it keeps its place among the renders around
/// it.
/// </para>
/// </remarks>
internal sealed class DashboardScript
{
    /// <summary>The script, relative to the document's base.</summary>
    internal const string Path = "./_content/Quartz.Dashboard/js/dashboard.js";

    /// <summary>What <see cref="IJSRuntime" /> asks of a type it reads an answer into.</summary>
    private const DynamicallyAccessedMemberTypes JsonSerialized =
        DynamicallyAccessedMemberTypes.PublicConstructors
        | DynamicallyAccessedMemberTypes.PublicFields
        | DynamicallyAccessedMemberTypes.PublicProperties;

    private readonly IJSRuntime jsRuntime;
    private readonly PageAuthorization? opening;

    /// <summary>The import, once a call has started it; started again when it failed.</summary>
    private Task? loading;

    public DashboardScript(IJSRuntime jsRuntime, PageAuthorization? opening = null)
    {
        this.jsRuntime = jsRuntime;
        this.opening = opening;
    }

    /// <summary>
    /// Puts a text of a page on the clipboard, for a visitor who may still have the page. <see langword="false" /> when
    /// they may not, or the browser did not take it.
    /// </summary>
    public async ValueTask<bool> CopyText(string text)
    {
        if (opening is not null && !await opening.StillAdmits().ConfigureAwait(true))
        {
            return false;
        }

        return await InvokeAsync<bool>("quartzDashboardClipboard.copyText", text).ConfigureAwait(true);
    }

    /// <summary>Calls a helper that answers nothing, once the script has loaded.</summary>
    public async ValueTask InvokeVoidAsync(string identifier, params object?[]? args)
    {
        await LoadAsync().ConfigureAwait(true);
        await jsRuntime.InvokeVoidAsync(identifier, args).ConfigureAwait(true);
    }

    /// <summary>Calls a helper and reads its answer, once the script has loaded.</summary>
    public async ValueTask<TValue> InvokeAsync<[DynamicallyAccessedMembers(JsonSerialized)] TValue>(string identifier, params object?[]? args)
    {
        await LoadAsync().ConfigureAwait(true);
        return await jsRuntime.InvokeAsync<TValue>(identifier, args).ConfigureAwait(true);
    }

    /// <summary>
    /// Stores a display preference in the browser: local storage, and the cookie the next prerender reads. A browser
    /// that cannot be reached, as during a prerender, keeps what it had: the choice still holds for this circuit.
    /// </summary>
    public async ValueTask SetPreference(string key, string value)
    {
        try
        {
            await InvokeVoidAsync("quartzDashboardPrefs.set", key, value).ConfigureAwait(true);
        }
        catch (System.Text.Json.JsonException)
        {
        }
        catch (JSException)
        {
        }
        catch (InvalidOperationException)
        {
        }
    }

    private Task LoadAsync()
    {
        if (loading is null || loading.IsFaulted || loading.IsCanceled)
        {
            loading = jsRuntime.InvokeVoidAsync("import", Path).AsTask();
        }

        return loading;
    }
}
