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

namespace Quartz;

/// <summary>
/// What one run achieved for one of the things it works through — a tenant, a file, an account: one item of a
/// <see cref="JobRunReport" />.
/// </summary>
/// <remarks>
/// <code>
/// items.Add(JobRunItem.Failed(tenant.Id, e.Message));
/// </code>
/// <para>
/// An item never changes the run's <see cref="JobRunReport.Result" />: <see cref="JobRunReport.FromItems" /> decides
/// a result from the items, and a job may report any result beside them.
/// </para>
/// </remarks>
public sealed record JobRunItem
{
    /// <summary>
    /// An item of a run.
    /// </summary>
    /// <param name="key">What names the item to a reader: a tenant id, a file name.</param>
    /// <param name="result">What the run achieved for it.</param>
    /// <param name="message">One line for a reader, or <see langword="null" />.</param>
    /// <exception cref="ArgumentException"><paramref name="key" /> is null, empty or white space.</exception>
    public JobRunItem(string key, JobRunResult result, string? message = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        Key = key;
        Result = result;
        Message = message;
    }

    /// <summary>
    /// What names the item to a reader: a tenant id, a file name. Cut to <see cref="JobRunReport.MaxItemKeyLength" />
    /// characters when recorded.
    /// </summary>
    public string Key { get; }

    /// <summary>
    /// What the run achieved for it, in the run's own words: succeeded, skipped, failed or cancelled.
    /// </summary>
    public JobRunResult Result { get; }

    /// <summary>
    /// One line for a reader, or <see langword="null" />. Cut to <see cref="JobRunReport.MaxItemMessageLength" />
    /// characters when recorded.
    /// </summary>
    public string? Message { get; }

    /// <summary>
    /// An item the run did its work for.
    /// </summary>
    /// <param name="key">What names the item to a reader.</param>
    /// <param name="message">One line for a reader, or <see langword="null" />.</param>
    /// <exception cref="ArgumentException"><paramref name="key" /> is null, empty or white space.</exception>
    public static JobRunItem Succeeded(string key, string? message = null) => new(key, JobRunResult.Succeeded, message);

    /// <summary>
    /// An item the run found nothing to do for. It counts as a success.
    /// </summary>
    /// <param name="key">What names the item to a reader.</param>
    /// <param name="message">One line for a reader, or <see langword="null" />.</param>
    /// <exception cref="ArgumentException"><paramref name="key" /> is null, empty or white space.</exception>
    public static JobRunItem Skipped(string key, string? message = null) => new(key, JobRunResult.Skipped, message);

    /// <summary>
    /// An item the run failed for.
    /// </summary>
    /// <param name="key">What names the item to a reader.</param>
    /// <param name="message">What went wrong, for a reader, or <see langword="null" />.</param>
    /// <exception cref="ArgumentException"><paramref name="key" /> is null, empty or white space.</exception>
    public static JobRunItem Failed(string key, string? message = null) => new(key, JobRunResult.Failed, message);
}
