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

namespace Quartz.Tests.AspNetCore.Dashboard.Support;

/// <summary>
/// The navigation of a circuit: an address asked for is the browser's only once it has answered, one round trip later,
/// which <see cref="Answer" /> is.
/// </summary>
internal sealed class LateNavigationManager : NavigationManager
{
    private readonly Queue<string> asked = new();

    public LateNavigationManager(string baseUri, string uri)
    {
        Initialize(baseUri, uri);
    }

    public List<(string Uri, bool Replace)> Navigations { get; } = [];

    /// <summary>The browser answers the oldest address it was asked for. Returns whether there was one.</summary>
    public bool Answer()
    {
        if (!asked.TryDequeue(out string? uri))
        {
            return false;
        }

        Visit(uri);
        return true;
    }

    /// <summary>The visitor goes to an address: by Back, or by a link.</summary>
    public void Visit(string uri)
    {
        Uri = uri;
        NotifyLocationChanged(isInterceptedLink: false);
    }

    protected override void NavigateToCore(string uri, NavigationOptions options)
    {
        string absolute = ToAbsoluteUri(uri).AbsoluteUri;
        Navigations.Add((absolute, options.ReplaceHistoryEntry));
        asked.Enqueue(absolute);
    }
}
