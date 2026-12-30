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

using Quartz.Extensibility;

namespace Quartz.Impl;

/// <summary>
/// Reads the runs a statistics query counts through a store's listing, for the default implementations of
/// <c>QueryExecutionStatistics</c> and <c>QueryJobExecutionStatistics</c>.
/// </summary>
internal static class ExecutionStatisticsReading
{
    private const int PageSize = 1000;

    /// <summary>
    /// Hands <paramref name="count" /> each run <paramref name="query" /> matches, once, newest first and a page at a
    /// time, up to <see cref="ExecutionStatistics.DefaultRowLimit" /> rows.
    /// </summary>
    /// <returns>Whether it stopped at the limit with rows left unread.</returns>
    public static async ValueTask<bool> CountPages(
        IExecutionHistoryStore store,
        ExecutionStatisticsQuery query,
        Action<ExecutionHistoryEntry> count,
        CancellationToken cancellationToken)
    {
        HashSet<string> counted = new(StringComparer.Ordinal);
        int read = 0;

        while (true)
        {
            // A group alone is narrowed by the key filter, which finds every row of the group and a few more;
            // the group is then matched exactly here.
            ExecutionHistoryQuery page = query.AsHistoryQuery(read, PageSize);
            if (query.JobGroup is not null && query.JobContains is null)
            {
                page = page with { JobContains = query.JobGroup };
            }

            PagedResult<ExecutionHistoryEntry> rows = await store.QueryExecutions(page, cancellationToken).ConfigureAwait(false);

            foreach (ExecutionHistoryEntry row in rows.Items)
            {
                // A row recorded while this reads pushes the older ones down a page, and is then read twice.
                bool seen = row.EntryId is { } entryId && !counted.Add(entryId);
                if (!seen && (query.JobGroup is null || string.Equals(row.JobGroup, query.JobGroup, StringComparison.Ordinal)))
                {
                    count(row);
                }
            }

            read += rows.Items.Count;
            if (!rows.HasMore || rows.Items.Count == 0)
            {
                return false;
            }

            if (read >= ExecutionStatistics.DefaultRowLimit)
            {
                return true;
            }
        }
    }
}
