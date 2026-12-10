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

using Quartz.Util;

namespace Quartz;

/// <summary>
/// Gives a job, or one trigger of it, a job timeout of its own, and reads it back (#4560).
/// </summary>
/// <remarks>
/// <para>
/// For a budget that is data rather than code: a schedule kept in an application's own table, each row a cron
/// expression and a timeout, where <see cref="JobTimeoutAttribute" /> would give every job of the type the same
/// budget. It is stored in the job's or the trigger's data map under <see cref="SchedulerConstants.JobTimeout" />,
/// as <see cref="SchedulerConstants.JobInput" /> is, so it needs no migration and goes wherever the data goes: a
/// manual run fired with <c>TriggerJob</c> takes the job's, and a backfill slot and a recovered firing take their
/// original trigger's.
/// </para>
/// <para>
/// <strong>Which budget a firing gets:</strong> its trigger's, else its job's, else the job type's
/// <see cref="JobTimeoutAttribute" />, else <c>AddJobTimeout</c>'s default. <see cref="TimeSpan.Zero" /> at any level
/// means no timeout, whatever comes after it.
/// </para>
/// <para>
/// <strong>Nothing enforces it without <c>AddJobTimeout</c>.</strong> The timeout middleware that call registers
/// reads it, as it reads the attribute, and where that call is written decides what the budget covers. A scheduler
/// that fires a firing carrying a budget with no middleware says so once in its log.
/// </para>
/// </remarks>
/// <seealso cref="JobTimeoutAttribute" />
/// <seealso cref="SchedulerConstants.JobTimeout" />
public static class JobTimeoutExtensions
{
    /// <summary>
    /// Gives every firing of the job a job timeout of its own, in place of its type's
    /// <see cref="JobTimeoutAttribute" /> and the scheduler's default; a trigger's own overrides it.
    /// </summary>
    /// <param name="builder">The job being built.</param>
    /// <param name="timeout">
    /// The budget; <see cref="TimeSpan.Zero" /> for no timeout at all; <see langword="null" /> for none of the job's
    /// own, which takes away one the builder already carries.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="timeout" /> is negative.</exception>
    public static JobBuilder<TJob> WithJobTimeout<[DynamicallyAccessedMembers(JobTypeMembers.Required)] TJob>(
        this JobBuilder<TJob> builder,
        TimeSpan? timeout) where TJob : IJob
    {
        ArgumentNullException.ThrowIfNull(builder);

        return timeout is { } budget
            ? builder.UsingJobData(SchedulerConstants.JobTimeout, Format(budget))
            : builder.WithoutJobData(SchedulerConstants.JobTimeout);
    }

    /// <inheritdoc cref="WithJobTimeout{TJob}(JobBuilder{TJob}, TimeSpan?)" path="/summary|/exception" />
    /// <param name="configurator">The job being configured.</param>
    /// <param name="timeout">
    /// The budget; <see cref="TimeSpan.Zero" /> for no timeout at all; <see langword="null" /> for none of the job's
    /// own.
    /// </param>
    public static IJobConfigurator<TJob> WithJobTimeout<[DynamicallyAccessedMembers(JobTypeMembers.Required)] TJob>(
        this IJobConfigurator<TJob> configurator,
        TimeSpan? timeout) where TJob : IJob
    {
        ArgumentNullException.ThrowIfNull(configurator);

        if (timeout is { } budget)
        {
            return configurator.UsingJobData(SchedulerConstants.JobTimeout, Format(budget));
        }

        // A configurator of somebody else's has nothing to take away from: it starts with no data.
        return configurator is JobBuilder<TJob> builder ? builder.WithoutJobData(SchedulerConstants.JobTimeout) : configurator;
    }

    /// <summary>
    /// Gives the trigger's firings a job timeout of their own, in place of the job's, its type's
    /// <see cref="JobTimeoutAttribute" /> and the scheduler's default.
    /// </summary>
    /// <param name="builder">The trigger being built.</param>
    /// <param name="timeout">
    /// The budget; <see cref="TimeSpan.Zero" /> for no timeout at all; <see langword="null" /> for none of the
    /// trigger's own, which takes away one the builder already carries — a trigger rebuilt with
    /// <see cref="ITrigger.GetTriggerBuilder" /> carries its data, budget included.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="timeout" /> is negative.</exception>
    public static TriggerBuilder<TJob> WithJobTimeout<[DynamicallyAccessedMembers(JobTypeMembers.Required)] TJob>(
        this TriggerBuilder<TJob> builder,
        TimeSpan? timeout) where TJob : IJob
    {
        ArgumentNullException.ThrowIfNull(builder);

        return timeout is { } budget
            ? builder.UsingJobData(SchedulerConstants.JobTimeout, Format(budget))
            : builder.WithoutJobData(SchedulerConstants.JobTimeout);
    }

    /// <inheritdoc cref="WithJobTimeout{TJob}(TriggerBuilder{TJob}, TimeSpan?)" path="/summary|/exception" />
    /// <param name="configurator">The trigger being configured.</param>
    /// <param name="timeout">
    /// The budget; <see cref="TimeSpan.Zero" /> for no timeout at all; <see langword="null" /> for none of the
    /// trigger's own.
    /// </param>
    public static ITriggerConfigurator<TJob> WithJobTimeout<[DynamicallyAccessedMembers(JobTypeMembers.Required)] TJob>(
        this ITriggerConfigurator<TJob> configurator,
        TimeSpan? timeout) where TJob : IJob
    {
        ArgumentNullException.ThrowIfNull(configurator);

        if (timeout is { } budget)
        {
            return configurator.UsingJobData(SchedulerConstants.JobTimeout, Format(budget));
        }

        // A configurator of somebody else's has nothing to take away from: it starts with no data.
        return configurator is TriggerBuilder<TJob> builder ? builder.WithoutJobData(SchedulerConstants.JobTimeout) : configurator;
    }

    /// <summary>
    /// The job's own job timeout, or <see langword="null" /> when it has none, or none that parses.
    /// </summary>
    /// <param name="job">The job.</param>
    public static TimeSpan? GetJobTimeout(this IJobDetail job)
    {
        ArgumentNullException.ThrowIfNull(job);

        return Read(job.JobDataMap, out _);
    }

    /// <summary>
    /// The trigger's own job timeout, or <see langword="null" /> when it has none, or none that parses.
    /// </summary>
    /// <param name="trigger">The trigger.</param>
    public static TimeSpan? GetJobTimeout(this ITrigger trigger)
    {
        ArgumentNullException.ThrowIfNull(trigger);

        return Read(trigger.JobDataMap, out _);
    }

    /// <summary>
    /// The budget a data map carries, or <see langword="null" /> when it carries none or one that does not parse,
    /// which <paramref name="unreadable" /> then holds as it was found.
    /// </summary>
    /// <remarks>
    /// Read from the map itself rather than from a merged one, so a firing that reads its trigger's and its job's
    /// creates neither map nor a merge of them.
    /// </remarks>
    internal static TimeSpan? Read(JobDataMap? map, out object? unreadable)
    {
        unreadable = null;
        if (map is null || !map.TryGetValue(SchedulerConstants.JobTimeout, out object? stored))
        {
            return null;
        }

        if (stored is string text && SchedulingFileValues.TryReadJobTimeout(text, out TimeSpan budget))
        {
            return budget;
        }

        unreadable = stored;
        return null;
    }

    private static string Format(TimeSpan budget)
    {
        if (budget < TimeSpan.Zero)
        {
            Throw.ArgumentOutOfRangeException(
                "timeout",
                $"A job timeout cannot be negative, and {budget:c} is. Use TimeSpan.Zero to say the firings have no timeout, or null for no budget of its own.");
        }

        return SchedulingFileValues.FormatJobTimeout(budget);
    }
}
