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
/// Whether a scheduler's History and Timeline show one node's runs: its client reads the history from this process's
/// memory, and the scheduler is a node of a cluster, whose other nodes record their runs in their own (#4506).
/// </summary>
internal static class HistoryScope
{
    /// <summary>
    /// Whether <paramref name="schedulerName" />'s history, read through <paramref name="api" />, is this node's runs
    /// alone. A client that cannot say where the history is, and a scheduler that cannot be read, are not.
    /// </summary>
    public static async ValueTask<bool> IsThisNodeOnly(IQuartzApiClient api, string schedulerName, CancellationToken cancellationToken)
    {
        if (api is not IHistoryScopeReader reader || !reader.IsHistoryInProcessMemory(schedulerName))
        {
            return false;
        }

        try
        {
            SchedulerDetailDto detail = await api.GetScheduler(schedulerName, cancellationToken).ConfigureAwait(false);
            return detail.Clustered;
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // A scheduler the page cannot read is one it says nothing about; the page's own reads report the failure
            return false;
        }
    }
}
