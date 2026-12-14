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
/// How <see cref="QuartzHostedService" /> starts and stops one scheduler.
/// </summary>
/// <remarks>
/// Named options, one instance per scheduler name, so a host running several schedulers can start
/// each on its own terms.
/// </remarks>
public sealed class QuartzHostedServiceOptions
{
    /// <summary>
    /// If <see langword="true" /> the scheduler will not allow shutdown process
    /// to return until all currently executing jobs have completed.
    /// </summary>
    public bool WaitForJobsToComplete { get; set; }

    /// <summary>
    /// <para>
    /// If not <see langword="null" /> the scheduler will start after specified delay.
    /// </para>
    /// <para>
    /// If <see cref="AwaitApplicationStarted"/> is true, the delay starts when application startup completes.
    /// </para>
    /// </summary>
    public TimeSpan? StartDelay { get; set; }

    /// <summary>
    /// If true (default), jobs will not be started until application startup completes.
    /// This avoids the running of jobs <em>during</em> application startup.
    /// </summary>
    public bool AwaitApplicationStarted { get; set; } = true;

    /// <summary>
    /// If <see langword="true" /> (the default) the hosted service starts the scheduler. Set it to
    /// <see langword="false" /> to have the scheduler built, initialized and bound but left in
    /// <see cref="SchedulerStatus.Created" />, for the application to start when it is ready.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A library that owns its own leader election, or a module that has work to do before anything
    /// may fire, wants the container to produce a scheduler without the host pressing start. The
    /// scheduler is still created and bound, so <see cref="ISchedulerRegistry" />, the dashboard and
    /// the HTTP API all see it; it simply is not running until something calls
    /// <see cref="IScheduler.Start" />.
    /// </para>
    /// <para>
    /// This wins over <see cref="AwaitApplicationStarted" /> and <see cref="StartDelay" />: both
    /// describe <em>when</em> the hosted service starts a scheduler, and it does not start this one at
    /// all.
    /// </para>
    /// <para>
    /// Shutdown is unaffected. The hosted service shuts down every scheduler it created, started or
    /// not, so opting out of the start is not opting out of the stop.
    /// </para>
    /// </remarks>
    public bool AutoStart { get; set; } = true;

    /// <summary>
    /// What happens when the scheduler fails a start the host does not wait for.
    /// <see cref="SchedulerStartFailureBehavior.Ignore" /> (the default) logs it and keeps the application
    /// running; <see cref="SchedulerStartFailureBehavior.StopHost" /> logs it, stops the host and makes the
    /// host's stop throw the failure, so the process exits with a non-zero code.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The host does not wait for a start with <see cref="AwaitApplicationStarted" />, the default, or
    /// with a <see cref="StartDelay" />: it is running by the time the scheduler starts, so a start that
    /// throws (a database that is down, a start refused beside a clustered node) cannot fail the host's
    /// start. Either way the failure is logged, as event <c>4038</c>, naming the scheduler and carrying
    /// the exception, and the scheduler is left as the failed start left it, usually in
    /// <see cref="SchedulerStatus.Created" />. Nothing starts it again, but the application can: its
    /// <see cref="IScheduler.Start" /> continues the first start from the step that failed. A start cancelled
    /// because the host is stopping is not a failure, and a scheduler the application has shut down is not
    /// started at all.
    /// </para>
    /// <para>
    /// A scheduler with neither is started inside the host's start, and a failure there fails the host's
    /// start whatever this says.
    /// </para>
    /// <para>
    /// Per scheduler, as every option here: a scheduler the application cannot run without says
    /// <see cref="SchedulerStartFailureBehavior.StopHost" />, and the others keep the default.
    /// </para>
    /// </remarks>
    public SchedulerStartFailureBehavior StartFailureBehavior { get; set; } = SchedulerStartFailureBehavior.Ignore;
}