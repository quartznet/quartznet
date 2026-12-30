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

namespace Quartz.Dashboard.Components;

/// <summary>
/// The address of a page that keeps its filters in it: written with <see cref="Replace" />, and read back with
/// <see cref="IsOvertaken" />, which tells the page's own late answers from a change made outside it.
/// </summary>
/// <remarks>
/// An address the page writes is the browser's only one round trip later, and then reaches the page as new parameters,
/// as Back or a link does. A page that wrote a second one in that time gets the first back while the second is under
/// way. Taken for a change from outside, it would undo the second: a filter box loses the letters typed since.
/// </remarks>
internal sealed class PageAddress
{
    /// <summary>What the page wrote and the browser has not answered, oldest first.</summary>
    private readonly List<string> _awaited = [];

    /// <summary>The address the browser was on, or last answered, when the oldest of <see cref="_awaited" /> was under way.</summary>
    private string? _overtaken;

    /// <summary>
    /// Replaces the history entry with <paramref name="address" />, relative to the base URI as
    /// <see cref="DashboardLink.To" /> writes it, unless the browser is on it or on its way to it. Returns whether it
    /// navigated.
    /// </summary>
    internal bool Replace(NavigationManager navigation, string address)
    {
        string? current = CurrentAddress(navigation);
        string? next = _awaited.Count > 0 ? _awaited[^1] : current;
        if (next is not null && SameAddress(address, next))
        {
            return false;
        }

        if (_awaited.Count == 0)
        {
            _overtaken = current;
        }

        _awaited.Add(address);
        navigation.NavigateTo(address, replace: true);
        return true;
    }

    /// <summary>
    /// Whether the address the page has been handed is one it has replaced since, so a newer one is under way and this
    /// one is to be ignored. A page asks each time it gets its parameters.
    /// </summary>
    internal bool IsOvertaken(NavigationManager navigation)
    {
        if (_awaited.Count == 0 || CurrentAddress(navigation) is not { } current)
        {
            return false;
        }

        if (_overtaken is not null && SameAddress(current, _overtaken))
        {
            // Rendered again before the next answer
            return true;
        }

        int answered = _awaited.FindIndex(address => SameAddress(address, current));
        if (answered < 0)
        {
            // Back, or a link: what the page wrote before it no longer matters
            _awaited.Clear();
            return false;
        }

        _awaited.RemoveRange(0, answered + 1);
        _overtaken = current;
        return _awaited.Count > 0;
    }

    /// <summary>
    /// The browser's address relative to the base URI. Not <c>ToBaseRelativePath</c>, which compares ordinally and throws
    /// when the casing of the two differs, as it can: the server matches routes ignoring case.
    /// </summary>
    private static string? CurrentAddress(NavigationManager navigation)
    {
        return DashboardLink.ToBaseRelative(navigation.Uri, navigation.BaseUri)?.TrimStart('/');
    }

    /// <summary>
    /// Whether two addresses are the same page and state: the path ignoring case, as routes match, so the browser's can
    /// differ from the configured one; the query exactly, because it holds names.
    /// </summary>
    private static bool SameAddress(string left, string right)
    {
        int leftPath = PathLength(left);
        int rightPath = PathLength(right);

        return left.AsSpan(0, leftPath).Equals(right.AsSpan(0, rightPath), StringComparison.OrdinalIgnoreCase)
               && left.AsSpan(leftPath).SequenceEqual(right.AsSpan(rightPath));
    }

    private static int PathLength(string address)
    {
        int query = address.IndexOf('?', StringComparison.Ordinal);
        return query < 0 ? address.Length : query;
    }
}
