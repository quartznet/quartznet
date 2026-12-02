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

using Bunit;

using FakeItEasy;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

using Quartz.AspNetCore;
using Quartz.Configuration;
using Quartz.Dashboard.Components.Shared;
using Quartz.Dashboard.Services;
using Quartz.Extensibility;
using Quartz.Impl;
using Quartz.Tests.AspNetCore.Support;

namespace Quartz.Tests.AspNetCore.Dashboard.Components;

/// <summary>
/// The warning a visitor sees when the application's audit could not record a change (#4505): it says how the change
/// ended, as the page's own toast does, and names what it was done to rather than the route.
/// </summary>
/// <remarks>
/// The client is the real in-process one over a fake scheduler, and the toasts are the ones the dashboard's toast
/// host draws.
/// </remarks>
public class AuditRecordWarningTest
{
    private const string SchedulerName = "acme";

    private static readonly TriggerKeyDto Trigger = new("reports", "nightly");

    public enum Ending
    {
        Done,
        NotApplied,
        Failed,
        Refused,
    }

    /// <summary>
    /// A resume that resumed, one that found nothing to resume, one that failed and one the auditor refused: each
    /// warning says which, so it never contradicts the page's toast beside it.
    /// </summary>
    [TestCase(Ending.Done, "The action on trigger reports.nightly was done, but the application's audit could not record it.")]
    [TestCase(Ending.NotApplied, "The action on trigger reports.nightly changed nothing, and the application's audit could not record it.")]
    [TestCase(Ending.Failed, "The action on trigger reports.nightly failed, and the application's audit could not record it.")]
    [TestCase(Ending.Refused, "The action on trigger reports.nightly was refused, and the application's audit could not record it.")]
    public async Task TheWarningSaysHowTheChangeEndedAndWhatItWasDoneTo(Ending ending, string warning)
    {
        RecordingAuditor auditor = new() { RecordThrows = new InvalidOperationException("the audit database is down") };
        if (ending == Ending.Refused)
        {
            auditor.Decide = static _ => OperatorActionDecision.Refuse("change freeze until 18:00");
        }

        using DashboardComponentContext context = Audited(auditor);
        IScheduler scheduler = FakeScheduler();
        if (ending == Ending.Failed)
        {
            A.CallTo(() => scheduler.ResumeTrigger(A<TriggerKey>._, A<CancellationToken>._)).ThrowsAsync(new SchedulerException("the store is gone"));
        }
        else
        {
            A.CallTo(() => scheduler.ResumeTrigger(A<TriggerKey>._, A<CancellationToken>._)).Returns(ending == Ending.Done);
        }

        InProcessQuartzApiClient client = ClientOver(scheduler, context);
        IRenderedComponent<ToastHost> toasts = context.Render<ToastHost>();

        try
        {
            await client.ResumeTrigger(SchedulerName, Trigger);
        }
        catch (Exception) when (ending is Ending.Failed or Ending.Refused)
        {
            // The page shows the failure or the refusal itself; the warning is the audit's.
        }

        toasts.WaitForAssertion(() => Warnings(toasts).Should().Equal(warning));
    }

    /// <summary>
    /// A selection is named by its count, as the selection bar counts it.
    /// </summary>
    [Test]
    public async Task ASelectionIsNamedByItsCount()
    {
        using DashboardComponentContext context = Audited(new RecordingAuditor { RecordThrows = new InvalidOperationException("the audit database is down") });
        IScheduler scheduler = FakeScheduler();
        A.CallTo(() => scheduler.PauseTriggers(A<IReadOnlyCollection<TriggerKey>>._, A<CancellationToken>._))
            .ReturnsLazily((IReadOnlyCollection<TriggerKey> keys, CancellationToken _) => keys.ToList());
        InProcessQuartzApiClient client = ClientOver(scheduler, context);
        IRenderedComponent<ToastHost> toasts = context.Render<ToastHost>();

        await client.PauseTriggers(SchedulerName, [new("reports", "a"), new("reports", "b"), new("billing", "c")]);

        toasts.WaitForAssertion(() => Warnings(toasts).Should().Equal(
            "The action on 3 selected triggers was done, but the application's audit could not record it."));
    }

    /// <summary>
    /// A job is named by its key, a group by its name.
    /// </summary>
    [Test]
    public async Task AJobAndAGroupAreNamedByTheirKeyAndName()
    {
        using DashboardComponentContext context = Audited(new RecordingAuditor { RecordThrows = new InvalidOperationException("the audit database is down") });
        IScheduler scheduler = FakeScheduler();
        InProcessQuartzApiClient client = ClientOver(scheduler, context);
        IRenderedComponent<ToastHost> toasts = context.Render<ToastHost>();

        await client.ResumeJob(SchedulerName, new JobKeyDto("reports", "nightly"));
        await client.ResumeTriggerGroup(SchedulerName, "billing");

        toasts.WaitForAssertion(() => Warnings(toasts).Should().Equal(
            "The action on job reports.nightly changed nothing, and the application's audit could not record it.",
            "The action on trigger group billing was done, but the application's audit could not record it."));
    }

    private static List<string> Warnings(IRenderedComponent<ToastHost> toasts)
    {
        return toasts.FindAll(".qz-toast-warning").Select(static toast => toast.TextContent.Trim()).ToList();
    }

    private static DashboardComponentContext Audited(RecordingAuditor auditor)
    {
        return new DashboardComponentContext(services: services =>
        {
            services.AddSingleton<OperatorAudit>();
            services.AddSingleton<IOperatorActionAuditor>(auditor);
        });
    }

    private static IScheduler FakeScheduler()
    {
        IScheduler scheduler = A.Fake<IScheduler>();
        A.CallTo(() => scheduler.SchedulerName).Returns(SchedulerName);
        return scheduler;
    }

    private static InProcessQuartzApiClient ClientOver(IScheduler scheduler, DashboardComponentContext context)
    {
        SchedulerRepository repository = new();
        repository.Bind(scheduler);

        return new InProcessQuartzApiClient(
            repository,
            A.Fake<ISchedulerRegistry>(),
            Options.Create(context.Options),
            A.Fake<IExecutionHistoryStore>(),
            context.Services,
            context.Services.GetRequiredService<SchedulerAuthorization>(),
            new AttachedStores(new SchedulerWindowRegistry(), new SchedulerTargets()));
    }
}
