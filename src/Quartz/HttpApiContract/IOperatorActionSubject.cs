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

namespace Quartz.HttpApiContract;

/// <summary>
/// What a request body names that the operator's action is done to, beyond the keys its route names: the keys of
/// a set, the job and trigger a schedule stores, a calendar (#4505).
/// </summary>
/// <remarks>
/// Read by the HTTP API when it hands the action to the application's <c>IOperatorActionAuditor</c>, so an
/// auditor sees every job a <c>DeleteJobs</c> deletes, not only the route. Default members, so a body
/// implements only what it carries; explicit implementations, so nothing here reaches the wire.
/// </remarks>
internal interface IOperatorActionSubject
{
    /// <summary>Every job the body names.</summary>
    IEnumerable<JobKey> SubjectJobs() => [];

    /// <summary>Every trigger the body names.</summary>
    IEnumerable<TriggerKey> SubjectTriggers() => [];

    /// <summary>The calendar the body names, or <see langword="null" />.</summary>
    string? SubjectCalendar() => null;
}

/// <summary>
/// The keys a body's key set names, skipping an entry the wire left out.
/// </summary>
internal static class OperatorActionSubjectKeys
{
    public static IEnumerable<JobKey> Jobs(KeyDto[]? keys)
    {
        return keys is null ? [] : keys.Where(static key => key is not null).Select(static key => key.AsJobKey());
    }

    public static IEnumerable<TriggerKey> Triggers(KeyDto[]? keys)
    {
        return keys is null ? [] : keys.Where(static key => key is not null).Select(static key => key.AsTriggerKey());
    }

    public static JobKey? Job(JobDetailDto? job)
    {
        return job is null || string.IsNullOrWhiteSpace(job.Name) ? null : new JobKey(job.Name, job.Group);
    }
}
