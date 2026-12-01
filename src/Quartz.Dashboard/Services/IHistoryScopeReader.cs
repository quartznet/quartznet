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
/// Whether a scheduler's execution history is kept in this process's memory, asked by the pages that read it: on a
/// clustered scheduler that is one node's runs, and the History and Timeline pages say so.
/// </summary>
/// <remarks>
/// Only the in-process client can answer, so only it implements this, and a page asks
/// <c>Api as IHistoryScopeReader</c>. For an HTTP target or an agent the dashboard cannot tell where the far side keeps
/// its history, and a client of an application's own may read anything, so the pages claim nothing there.
/// <see cref="IQuartzApiClient" /> is public, and nothing is added to it for a question only one client can answer.
/// </remarks>
internal interface IHistoryScopeReader
{
    /// <summary>
    /// Whether <paramref name="schedulerKey" />'s history is read from a store in this process's memory.
    /// </summary>
    bool IsHistoryInProcessMemory(string schedulerKey);
}
