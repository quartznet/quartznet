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
/// What <see cref="QuartzHostedService" /> does when a scheduler it starts after the host has started
/// fails to start: <see cref="QuartzHostedServiceOptions.StartFailureBehavior" />.
/// </summary>
/// <remarks>
/// <para>
/// Modelled on <c>HostOptions.BackgroundServiceExceptionBehavior</c>, with the opposite default. Quartz
/// does not use that enum: it is in <c>Microsoft.Extensions.Hosting</c>, which Quartz does not reference,
/// and its zero value is <c>StopHost</c>, while a 4.10.0 application that starts today must go on starting.
/// </para>
/// <para>
/// It applies to the starts the host does not wait for: a scheduler with
/// <see cref="QuartzHostedServiceOptions.AwaitApplicationStarted" />, the default, or with a
/// <see cref="QuartzHostedServiceOptions.StartDelay" />. A scheduler started inside the host's own start
/// fails the host's start whatever this says, as it always has.
/// </para>
/// </remarks>
public enum SchedulerStartFailureBehavior
{
    /// <summary>
    /// The failure is logged, as event <c>4038</c>, and the application keeps running without the
    /// scheduler, which nothing starts again; the application's own <see cref="IScheduler.Start" /> continues
    /// the first start from the step that failed. The default, and what 4.10.0 did, except that 4.10.0 said nothing.
    /// </summary>
    Ignore = 0,

    /// <summary>
    /// The failure is logged, as event <c>4038</c>, then the host is asked to stop, as event <c>4039</c>
    /// says, through <c>IHostApplicationLifetime.StopApplication</c>. The host shuts down as on any other
    /// stop, every scheduler included, and the hosted service's <c>StopAsync</c> then throws the start
    /// failure, so the host's stop fails and <c>RunAsync</c> throws: an application that does not catch it
    /// exits with a non-zero code, on the .NET 10 host and the .NET 11 host alike.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A supervisor that goes by the process exit code, such as systemd or a container's restart policy,
    /// restarts it. A Windows service is not restarted: the host stops its lifetime before it rethrows, and
    /// <c>WindowsServiceLifetime</c> reports the service stopped with exit code 0, so the service control
    /// manager records a clean stop and runs no recovery action. Such a service reports the failure itself.
    /// </para>
    /// <para>
    /// The BCL's own <c>StopHost</c> differs between the two hosts: the .NET 11 host rethrows a background
    /// service's exception from its stop, so <c>RunAsync</c> throws; the .NET 10 host does not.
    /// </para>
    /// </remarks>
    StopHost = 1,
}
