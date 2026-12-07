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

using Microsoft.Extensions.DependencyInjection;

using Quartz.Core;
using Quartz.Dashboard.Services;
using Quartz.Impl.Matchers;
using Quartz.Spi;

namespace Quartz.Dashboard.Plugins;

public sealed class DashboardHistoryPlugin : ISchedulerPlugin, IJobListener
{
    [Obsolete("ServiceProvider is now stored per-scheduler in SchedulerContext. This property will be removed in a future version.")]
    public static IServiceProvider? ServiceProvider { get; set; }

    private IScheduler? scheduler;

    public string Name { get; private set; } = "QuartzDashboardHistory";

    public Task Initialize(string pluginName, IScheduler scheduler, CancellationToken cancellationToken = default)
    {
        Name = pluginName;
        this.scheduler = scheduler;
        scheduler.ListenerManager.AddJobListener(this, EverythingMatcher<JobKey>.AllJobs());
        return Task.CompletedTask;
    }

    public Task Start(CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task Shutdown(CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task JobToBeExecuted(IJobExecutionContext context, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task JobExecutionVetoed(IJobExecutionContext context, CancellationToken cancellationToken = default) => Task.CompletedTask;

    /// <remarks>
    /// The row's exception message is what the job threw, read by <see cref="JobFailure.MessageOf" />: the run shell's
    /// wrapper says the same of every failure (#3992).
    /// </remarks>
    public Task JobWasExecuted(IJobExecutionContext context, JobExecutionException? jobException, CancellationToken cancellationToken = default)
    {
        try
        {
            IServiceProvider? sp = null;
            if (scheduler?.Context is { } ctx
                && ctx.TryGetValue(DashboardPluginKeys.ServiceProvider, out var value))
            {
                sp = value as IServiceProvider;
            }

#pragma warning disable CS0618 // Type or member is obsolete
            sp ??= ServiceProvider;
#pragma warning restore CS0618

            IDashboardHistoryStore? store = sp?.GetService<IDashboardHistoryStore>();
            if (store is null)
            {
                return Task.CompletedTask;
            }

            DashboardHistoryEntry entry = new(
                SchedulerName: context.Scheduler.SchedulerName,
                JobGroup: context.JobDetail.Key.Group,
                JobName: context.JobDetail.Key.Name,
                TriggerGroup: context.Trigger.Key.Group,
                TriggerName: context.Trigger.Key.Name,
                FiredAtUtc: context.FireTimeUtc,
                DurationMs: (long) context.JobRunTime.TotalMilliseconds,
                Succeeded: jobException is null,
                ExceptionMessage: jobException is null ? null : JobFailure.MessageOf(jobException));

            store.Add(entry);
            return Task.CompletedTask;
        }
        catch (ObjectDisposedException)
        {
            return Task.CompletedTask;
        }
    }
}
