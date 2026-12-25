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

using Microsoft.Extensions.Logging;

using Quartz.Diagnostics;

namespace Quartz.Jobs;

/// <summary>
/// Inspects a file and compares whether its "last modified date" has changed
/// since the last time it was inspected.  If the file has been updated, the
/// job invokes a "call-back" method on an identified
/// <see cref="IFileScanListener" /> that can be found in the
/// <see cref="SchedulerContext" />.
/// </summary>
/// <remarks>
/// What is watched is configured through the job data keys below. <see cref="FileScanOptions" />
/// names them all, and <see cref="JobConfiguratorExtensions.UsingFileScanOptions{TConfigurator}" />
/// writes them, so the settings can be given as a value rather than as string keys; the keys stay the
/// persisted form either way.
/// </remarks>
/// <author>James House</author>
/// <author>Marko Lahma (.NET)</author>
/// <seealso cref="IFileScanListener" />
[DisallowConcurrentExecution]
[PersistJobDataAfterExecution]
public class FileScanJob : IJob
{
    /// <summary>
    /// JobDataMap key with which to specify the name of the file to monitor.
    /// </summary>
    public const string FileName = "FILE_NAME";

    /// <summary>
    /// JobDataMap key with which to specify the <see cref="IFileScanListener" />
    /// to be notified when the file contents change.
    /// </summary>
    public const string FileScanListenerName = "FILE_SCAN_LISTENER_NAME";

    /// <summary>
    /// <see cref="JobDataMap" /> key with which to specify a long
    /// value that represents the minimum number of milliseconds that must have
    /// past since the file's last modified time in order to consider the file
    /// new/altered.  This is necessary because another process may still be
    /// in the middle of writing to the file when the scan occurs, and the
    /// file may therefore not yet be ready for processing.
    ///
    /// <para>If this parameter is not specified, a default value of
    /// 5000 (five seconds) will be used.</para>
    /// <para><see cref="FileScanOptions.MinimumUpdateAge" /> says the same thing as a <see cref="TimeSpan" />.</para>
    /// </summary>
    public const string MinimumUpdateAge = "MINIMUM_UPDATE_AGE";

    private const string LastModifiedTime = "LAST_MODIFIED_TIME";

    /// <summary>
    /// Gets the log.
    /// </summary>
    /// <value>The log.</value>
    private ILogger<FileScanJob> logger { get; }

    private readonly TimeProvider timeProvider;

    /// <summary>
    /// Initializes a new instance of the <see cref="FileScanJob"/> class.
    /// </summary>
    /// <param name="timeProvider">
    /// The clock deciding how recently the file must have been written to still count as being
    /// written to. <see langword="null" /> takes <see cref="TimeProvider.System" />.
    /// </param>
    public FileScanJob(TimeProvider? timeProvider = null)
    {
        this.timeProvider = timeProvider ?? TimeProvider.System;
        logger = LogProvider.CreateLogger<FileScanJob>();
    }

    /// <summary>
    /// Called by the <see cref="IScheduler" /> when a <see cref="ITrigger" />
    /// fires that is associated with the <see cref="IJob" />.
    /// <para>
    /// The implementation may wish to set a  result object on the
    /// JobExecutionContext before this method exits.  The result itself
    /// is meaningless to Quartz, but may be informative to
    /// <see cref="IJobListener" />s or
    /// <see cref="ITriggerListener" />s that are watching the job's
    /// execution.
    /// </para>
    /// </summary>
    /// <param name="context">The execution context.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <seealso cref="IJob">
    /// </seealso>
    public virtual async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
    {
        JobDataMap mergedJobDataMap = context.MergedJobDataMap;
        SchedulerContext schedCtxt;
        try
        {
            schedCtxt = context.Scheduler.Context;
        }
        catch (SchedulerException e)
        {
            throw new JobExecutionException("Error obtaining scheduler context.", e);
        }

        FileScanOptions options = FileScanOptions.FromJobData(mergedJobDataMap);
        string fileName = options.FileName;

        IFileScanListener? listener = (IFileScanListener?) schedCtxt[options.ScanListenerName];

        if (listener is null)
        {
            throw new JobExecutionException($"FileScanListener named '{options.ScanListenerName}' not found in SchedulerContext");
        }

        DateTimeOffset? lastTime = mergedJobDataMap.ReadTimestamp(LastModifiedTime);

        DateTimeOffset? newTime = GetLastModifiedTime(fileName);

        if (newTime is null)
        {
            logger.FileDoesNotExist(fileName);
            return;
        }

        if (lastTime is not null && newTime != lastTime)
        {
            DateTimeOffset maxAgeTime = timeProvider.GetUtcNow() - options.MinimumUpdateAge;
            if (newTime > maxAgeTime)
            {
                // The recorded time stays as it is, so that a later scan still sees the change.
                logger.FileUpdatedTooRecently(fileName);
                return;
            }

            // notify call back...
            logger.FileUpdated(fileName);
            await listener.FileUpdated(fileName, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            logger.FileUnchanged(fileName);
        }

        context.JobDetail.JobDataMap[LastModifiedTime] = newTime.Value;
    }

    /// <summary>
    /// Reads the time the file was last written to.
    /// </summary>
    /// <param name="fileName">Name of the file.</param>
    /// <returns>
    /// The last write time, or <see langword="null" /> when nothing exists at that path.
    /// </returns>
    protected virtual DateTimeOffset? GetLastModifiedTime(string fileName)
    {
        FileInfo file = new FileInfo(fileName);

        if (!File.Exists(file.FullName) && !Directory.Exists(file.FullName))
        {
            return null;
        }

        return new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero);
    }
}