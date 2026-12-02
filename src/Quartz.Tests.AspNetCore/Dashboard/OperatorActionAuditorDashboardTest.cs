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

using System.Security.Claims;

using FakeItEasy;

using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using Quartz.AspNetCore;
using Quartz.Configuration;
using Quartz.Dashboard.Services;
using Quartz.Extensibility;
using Quartz.Impl;
using Quartz.Tests.AspNetCore.Dashboard.Support;
using Quartz.Tests.AspNetCore.Support;

using SchedulerRoutes = Quartz.HttpApiContract.SchedulerRoutes;
using WireRoute = Quartz.HttpApiContract.WireRoute;

namespace Quartz.Tests.AspNetCore.Dashboard;

/// <summary>
/// The dashboard hands every change a visitor makes to the application's <see cref="IOperatorActionAuditor" />, in
/// the circuit's scope, after the role and before the scheduler, and tells it how the change ended (#4505).
/// </summary>
/// <remarks>
/// The client is the real one, the scheduler a fake that records what reached it, and the auditor one that keeps
/// what it was asked and told. Every change goes through the client, so this is what every page does.
/// </remarks>
public class OperatorActionAuditorDashboardTest
{
    private const string SchedulerName = "acme";
    private const string Policy = "QuartzOperators";

    private static readonly JobKeyDto Job = new("reports", "nightly");
    private static readonly TriggerKeyDto Trigger = new("reports", "nightly");

    private readonly List<IDisposable> disposables = [];

    [TearDown]
    public void TearDown()
    {
        foreach (IDisposable disposable in disposables)
        {
            disposable.Dispose();
        }

        disposables.Clear();
    }

    /// <summary>
    /// Every member of the client that changes something — the sweep <see cref="ClientAccessSweepTest" /> holds to
    /// the roles — asks the auditor once, as its route and at its route's level, and tells it once how it ended.
    /// </summary>
    [Test]
    public async Task EveryMutatingMemberIsAuthorizedAndRecordedOnce()
    {
        List<string> wrong = [];
        foreach ((string member, WireRoute route, bool data, Func<InProcessQuartzApiClient, Task> call) in ClientAccessSweepTest.Operations)
        {
            Harness harness = Build(new RecordingAuditor());
            await Answered(() => call(harness.Client));

            List<OperatorAction> asked = harness.Auditor.Asked;
            if (asked.Count != 1 || asked[0].Operation != route.Name || asked[0].Channel != OperatorChannel.Dashboard
                || asked[0].Access != SchedulerRoutes.RequiredAccess(route, data) || asked[0].SchedulerName != SchedulerName)
            {
                wrong.Add($"{member} asked {string.Join(", ", asked.Select(action => $"{action.Operation} at {action.Access}"))}");
            }

            if (harness.Auditor.Recorded.Count != 1)
            {
                wrong.Add($"{member} was recorded {harness.Auditor.Recorded.Count} times");
            }
        }

        wrong.Should().BeEmpty();
    }

    /// <summary>
    /// The same sweep refused by the auditor: every member is refused with the reason, and none reaches the
    /// scheduler.
    /// </summary>
    [Test]
    public async Task EveryMutatingMemberIsRefusedBeforeTheScheduler()
    {
        List<string> wrong = [];
        foreach ((string member, _, _, Func<InProcessQuartzApiClient, Task> call) in ClientAccessSweepTest.Operations)
        {
            Harness harness = Build(new RecordingAuditor { Decide = static _ => OperatorActionDecision.Refuse("not today") });
            try
            {
                await call(harness.Client);
                wrong.Add($"{member} was not refused");
            }
            catch (OperationRefusedException refusal) when (refusal.Reason == "not today")
            {
                // Refused with the auditor's reason, as it should be.
            }

            if (harness.ReachedTheScheduler() is { } reached)
            {
                wrong.Add($"{member} was refused after {reached} reached the scheduler");
            }
        }

        wrong.Should().BeEmpty();
    }

    /// <summary>
    /// A refusal reaches no scheduler, and the visitor is told its reason the way a role refusal tells them the
    /// role: the exception every page shows in its toast and enters in the Action Log.
    /// </summary>
    [Test]
    public async Task ARefusalReachesNoSchedulerAndSaysItsReason()
    {
        Harness harness = Build(new RecordingAuditor { Decide = static _ => OperatorActionDecision.Refuse("change freeze until 18:00") });

        Func<Task> pause = async () => await harness.Client.PauseJob(SchedulerName, Job);

        OperationRefusedException refusal = (await pause.Should().ThrowAsync<OperationRefusedException>()).Which;
        refusal.Message.Should().Be("Not authorized for PauseJob on scheduler 'acme': change freeze until 18:00");
        refusal.Reason.Should().Be("change freeze until 18:00");
        harness.ReachedTheScheduler().Should().BeNull("nothing an auditor refused may reach the scheduler");

        OperatorAction asked = harness.Auditor.Asked.Should().ContainSingle().Which;
        asked.Channel.Should().Be(OperatorChannel.Dashboard);
        asked.Operation.Should().Be("PauseJob");
        asked.Access.Should().Be(SchedulerAccess.Operate);
        asked.SchedulerName.Should().Be(SchedulerName);
        asked.Jobs.Should().Equal(new JobKey("nightly", "reports"));
        asked.User.Identity!.Name.Should().Be("visitor");

        (OperatorAction _, OperatorActionOutcome outcome) = harness.Auditor.Recorded.Should().ContainSingle().Which;
        outcome.Result.Should().Be(OperatorActionResult.Refused);
        outcome.Message.Should().Be("change freeze until 18:00");
    }

    /// <summary>
    /// How the change ended: done, not applied when the scheduler answered that nothing changed — a pause of a job
    /// that does not exist — and failed when it threw, which the visitor still sees.
    /// </summary>
    [TestCase(true, OperatorActionResult.Done)]
    [TestCase(false, OperatorActionResult.NotApplied)]
    public async Task TheOutcomeIsRecordedOnceTheSchedulerAnswered(bool paused, OperatorActionResult expected)
    {
        Harness harness = Build(new RecordingAuditor());
        A.CallTo(() => harness.Scheduler.PauseJob(A<JobKey>._, A<CancellationToken>._)).Returns(paused);

        (await harness.Client.PauseJob(SchedulerName, Job)).Should().Be(paused);

        harness.Auditor.Recorded.Should().ContainSingle().Which.Outcome.Result.Should().Be(expected);
    }

    [Test]
    public async Task AChangeThatThrowsIsRecordedAsFailedAndStillThrows()
    {
        Harness harness = Build(new RecordingAuditor());
        InvalidOperationException failure = new("the store is gone");
        A.CallTo(() => harness.Scheduler.DeleteJob(A<JobKey>._, A<CancellationToken>._)).ThrowsAsync(failure);

        Func<Task> delete = async () => await harness.Client.DeleteJob(SchedulerName, Job);

        await delete.Should().ThrowAsync<InvalidOperationException>().WithMessage("the store is gone");
        OperatorActionOutcome outcome = harness.Auditor.Recorded.Should().ContainSingle().Which.Outcome;
        outcome.Result.Should().Be(OperatorActionResult.Failed);
        outcome.Exception.Should().BeSameAs(failure);
        outcome.Message.Should().Be("the store is gone");
    }

    /// <summary>
    /// A change the visitor's role does not allow is recorded as refused, with the role it needed, and the auditor
    /// is not asked: the policy already said no.
    /// </summary>
    [Test]
    public async Task ARoleRefusalIsRecordedAsRefusedWithoutAsking()
    {
        Harness harness = Build(new RecordingAuditor(), role: SchedulerAccess.Operate, policy: Policy);

        Func<Task> delete = async () => await harness.Client.DeleteJob(SchedulerName, Job);

        await delete.Should().ThrowAsync<OperationRefusedException>().WithMessage("*it needs Administer.");
        harness.Auditor.Asked.Should().BeEmpty();
        (OperatorAction action, OperatorActionOutcome outcome) = harness.Auditor.Recorded.Should().ContainSingle().Which;
        outcome.Result.Should().Be(OperatorActionResult.Refused);
        outcome.Message.Should().Be("needs Administer");
        action.Operation.Should().Be("DeleteJob");
        action.Access.Should().Be(SchedulerAccess.Administer);
        action.Jobs.Should().Equal(new JobKey("nightly", "reports"));
    }

    /// <summary>
    /// Reads never reach an auditor, and neither does a change <c>ReadOnly</c> refuses: that refuses everybody,
    /// before anything is looked up.
    /// </summary>
    [Test]
    public async Task ReadsAndReadOnlyNeverReachTheAuditor()
    {
        Harness harness = Build(new RecordingAuditor());
        await Answered(() => harness.Client.GetScheduler(SchedulerName).AsTask());
        await Answered(() => harness.Client.GetTriggerState(SchedulerName, Trigger).AsTask());
        await Answered(() => harness.Client.GetJobDetail(SchedulerName, Job).AsTask());

        Harness readOnly = Build(harness.Auditor, readOnly: true);
        Func<Task> delete = async () => await readOnly.Client.DeleteJob(SchedulerName, Job);
        await delete.Should().ThrowAsync<InvalidOperationException>().WithMessage("Quartz dashboard is configured as read-only.");

        harness.Auditor.Asked.Should().BeEmpty();
        harness.Auditor.Recorded.Should().BeEmpty();
    }

    /// <summary>
    /// <see cref="OperatorActionDecision.Allow(string?)" /> names who the scheduler records as having asked: a
    /// run's <c>RequestedBy</c> (#4504), and a pause's, reasonless or not. The auditor is asked with the visitor's
    /// name, and told the outcome with its own.
    /// </summary>
    [Test]
    public async Task AnAuditorNamesTheRequesterOfARunAndOfAPause()
    {
        Harness harness = Build(new RecordingAuditor { Decide = static _ => OperatorActionDecision.Allow("audit:7") });

        // TriggerJobOptions travels to the scheduler as the run's trigger data, where the requester is stamped (#4504).
        JobDataMap? run = null;
        A.CallTo(() => harness.Scheduler.TriggerJob(A<JobKey>._, A<JobDataMap?>._, A<CancellationToken>._))
            .Invokes((JobKey _, JobDataMap? data, CancellationToken _) => run = data);
        List<PauseDetails> pauses = [];
        A.CallTo(() => harness.Scheduler.PauseJobWith(A<JobKey>._, A<PauseDetails?>._, A<CancellationToken>._))
            .Invokes((JobKey _, PauseDetails? details, CancellationToken _) => pauses.Add(details!))
            .Returns(true);
        A.CallTo(() => harness.Scheduler.PauseTriggerWith(A<TriggerKey>._, A<PauseDetails?>._, A<CancellationToken>._))
            .Invokes((TriggerKey _, PauseDetails? details, CancellationToken _) => pauses.Add(details!))
            .Returns(true);

        await harness.Client.TriggerJob(SchedulerName, Job);
        await harness.Client.PauseJobWith(SchedulerName, Job, new PauseDetails { Reason = "maintenance", RequestedBy = "visitor" });
        await harness.Client.PauseTrigger(SchedulerName, Trigger);

        run.Should().NotBeNull();
        run![SchedulerConstants.RequestedBy].Should().Be("audit:7");
        pauses.Should().HaveCount(2);
        pauses[0].RequestedBy.Should().Be("audit:7");
        pauses[0].Reason.Should().Be("maintenance", "naming the requester keeps the reason the visitor typed");
        pauses[1].RequestedBy.Should().Be("audit:7", "a reasonless pause an auditor names a requester for records it");
        A.CallTo(() => harness.Scheduler.PauseTrigger(A<TriggerKey>._, A<CancellationToken>._)).MustNotHaveHappened();

        harness.Auditor.Asked.Select(action => action.RequestedBy).Should().Equal("visitor", "visitor", null);
        harness.Auditor.Asked[1].Reason.Should().Be("maintenance");
        harness.Auditor.Recorded.Select(record => record.Action.RequestedBy).Should().Equal("audit:7", "audit:7", "audit:7");
    }

    /// <summary>
    /// A selection is one change — the scheduler's own key-set member, one transaction — so it is one action that
    /// names every key, not one per row.
    /// </summary>
    [Test]
    public async Task ASelectionOfThreeTriggersIsOneActionNamingAllThree()
    {
        Harness harness = Build(new RecordingAuditor());
        TriggerKeyDto[] selected = [new("reports", "a"), new("reports", "b"), new("billing", "c")];

        await harness.Client.PauseTriggersWith(SchedulerName, selected, new PauseDetails { Reason = "quiet hours" });

        OperatorAction action = harness.Auditor.Asked.Should().ContainSingle().Which;
        action.Operation.Should().Be("PauseTriggerKeys");
        action.Triggers.Should().Equal(new TriggerKey("a", "reports"), new TriggerKey("b", "reports"), new TriggerKey("c", "billing"));
        action.Reason.Should().Be("quiet hours");
        harness.Auditor.Recorded.Should().ContainSingle();
    }

    /// <summary>
    /// A group change names its group as the matcher the scheduler is handed.
    /// </summary>
    [Test]
    public async Task AGroupChangeNamesItsGroup()
    {
        Harness harness = Build(new RecordingAuditor());

        await harness.Client.ResumeJobGroup(SchedulerName, "billing");

        harness.Auditor.Asked.Should().ContainSingle().Which.Group.Should().Be(NameMatcher.NameEquals("billing"));
    }

    /// <summary>
    /// The auditor is the circuit's: a scoped auditor is resolved from the scope the client was built in, so each
    /// circuit has its own.
    /// </summary>
    [Test]
    public async Task TheAuditorIsResolvedInTheCircuitsScope()
    {
        ServiceCollection services = Services(logs: new RecordingLoggerProvider());
        services.AddScoped<IOperatorActionAuditor, ScopedAuditor>();
        ServiceProvider provider = services.BuildServiceProvider();
        disposables.Add(provider);

        IServiceScope first = provider.CreateScope();
        IServiceScope second = provider.CreateScope();
        disposables.Add(first);
        disposables.Add(second);

        IScheduler scheduler = FakeScheduler();
        await Client(scheduler, first.ServiceProvider, provider, SchedulerAccess.Administer, policy: null, readOnly: false).PauseJob(SchedulerName, Job);
        await Client(scheduler, second.ServiceProvider, provider, SchedulerAccess.Administer, policy: null, readOnly: false).ResumeJob(SchedulerName, Job);

        ((ScopedAuditor) first.ServiceProvider.GetRequiredService<IOperatorActionAuditor>()).Operations.Should().Equal("PauseJob", "PauseJob");
        ((ScopedAuditor) second.ServiceProvider.GetRequiredService<IOperatorActionAuditor>()).Operations.Should().Equal("ResumeJob", "ResumeJob");
    }

    /// <summary>
    /// An auditor that throws refuses the change: the audit is mandatory, so a change it could not write is not
    /// made. The visitor is told so, and the failure is logged as <c>9120</c>.
    /// </summary>
    [Test]
    public async Task AnAuditorThatThrowsWhileAuthorizingRefusesTheChange()
    {
        Harness harness = Build(new RecordingAuditor { AuthorizeThrows = new InvalidOperationException("the audit database is down") });

        Func<Task> pause = async () => await harness.Client.PauseTrigger(SchedulerName, Trigger);

        (await pause.Should().ThrowAsync<OperationRefusedException>()).Which.Message.Should()
            .Be("Not authorized for PauseTrigger on scheduler 'acme': the audit could not be written");
        harness.ReachedTheScheduler().Should().BeNull();
        harness.Auditor.Recorded.Should().ContainSingle().Which.Outcome.Result.Should().Be(OperatorActionResult.Refused);

        RecordedLogEntry logged = harness.Logs.WithEventId(9120).Should().ContainSingle().Which;
        logged.Level.Should().Be(LogLevel.Error);
        logged.Message.Should().Contain("RecordingAuditor").And.Contain("PauseTrigger").And.Contain("acme");
    }

    /// <summary>
    /// An auditor that throws while recording changes nothing about the change, which was made: the visitor is
    /// warned that its audit failed, and the failure is logged as <c>9121</c>.
    /// </summary>
    [Test]
    public async Task AnAuditorThatThrowsWhileRecordingWarnsTheVisitor()
    {
        Harness harness = Build(new RecordingAuditor { RecordThrows = new InvalidOperationException("the audit database is down") });
        A.CallTo(() => harness.Scheduler.ResumeTrigger(A<TriggerKey>._, A<CancellationToken>._)).Returns(true);

        (await harness.Client.ResumeTrigger(SchedulerName, Trigger)).Should().BeTrue();

        ToastMessage toast = harness.Toasts.Messages.Should().ContainSingle().Which;
        toast.Message.Should().Be("The action on trigger reports.nightly was done, but the application's audit could not record it.");
        toast.Level.Should().Be(ToastLevel.Warning);
        RecordedLogEntry logged = harness.Logs.WithEventId(9121).Should().ContainSingle().Which;
        logged.Level.Should().Be(LogLevel.Error);
        logged.Message.Should().Contain("ResumeTrigger").And.Contain("Done");
    }

    /// <summary>
    /// The record's token ends with the host, not with the visitor's circuit: a visitor who closed the tab still
    /// gets the change recorded.
    /// </summary>
    [Test]
    public async Task TheRecordIsNotCancelledWithTheVisitor()
    {
        Harness harness = Build(new RecordingAuditor());
        using CancellationTokenSource circuit = new();
        A.CallTo(() => harness.Scheduler.ResumeJob(A<JobKey>._, A<CancellationToken>._))
            .Invokes(() => circuit.Cancel())
            .Returns(true);

        await harness.Client.ResumeJob(SchedulerName, Job, circuit.Token);

        harness.Auditor.RecordTokens.Should().ContainSingle().Which.CanBeCanceled.Should().BeFalse(
            "outside a host the token is None; under one it is the host's stopping, never the visitor's");
    }

    /// <summary>
    /// With no auditor registered the audit is inactive: the client asks nothing and builds no action, which is the
    /// whole of what a deployment without one pays.
    /// </summary>
    [Test]
    public async Task WithNoAuditorRegisteredNothingIsAsked()
    {
        ServiceProvider provider = Services(new RecordingLoggerProvider()).BuildServiceProvider();
        disposables.Add(provider);

        OperatorAudit.Of(provider).Should().BeNull();
        provider.GetRequiredService<OperatorAudit>().IsActive.Should().BeFalse();

        IScheduler scheduler = FakeScheduler();
        A.CallTo(() => scheduler.PauseJob(A<JobKey>._, A<CancellationToken>._)).Returns(true);
        (await Client(scheduler, provider, provider, SchedulerAccess.Administer, policy: null, readOnly: false).PauseJob(SchedulerName, Job)).Should().BeTrue();
    }

    /// <summary>
    /// Runs a read for what it asks, whatever the fake answers: a read the fake cannot answer still asked nothing
    /// of the audit.
    /// </summary>
    private static async Task Answered(Func<Task> read)
    {
        try
        {
            await read();
        }
        catch (Exception exception) when (exception is not OperationRefusedException)
        {
            // The fake answers with defaults some reads cannot use; what matters is what the audit was asked.
        }
    }

    private Harness Build(RecordingAuditor auditor, SchedulerAccess? role = SchedulerAccess.Administer, string? policy = null, bool readOnly = false)
    {
        RecordingLoggerProvider logs = new();
        ServiceCollection services = Services(logs);
        services.AddSingleton<IOperatorActionAuditor>(auditor);
        ServiceProvider provider = services.BuildServiceProvider();
        disposables.Add(provider);
        IServiceScope scope = provider.CreateScope();
        disposables.Add(scope);

        IScheduler scheduler = FakeScheduler();
        InProcessQuartzApiClient client = Client(scheduler, scope.ServiceProvider, provider, role, policy, readOnly);
        return new Harness(client, scheduler, auditor, logs, scope.ServiceProvider.GetRequiredService<ToastService>());
    }

    private static ServiceCollection Services(RecordingLoggerProvider logs)
    {
        ServiceCollection services = new();
        services.AddLogging(logging => logging.AddProvider(logs));
        services.AddSingleton<OperatorAudit>();
        services.AddSingleton<DashboardAuditLog>();
        services.AddScoped<ToastService>();
        services.AddAuthorizationBuilder().AddPolicy(Policy, builder => builder.RequireSchedulerRoles(roles =>
        {
            roles.Viewers.Add("quartz-viewer");
            roles.Operators.Add("quartz-operator");
            roles.Administrators.Add("quartz-admin");
        }));
        return services;
    }

    private static InProcessQuartzApiClient Client(IScheduler scheduler, IServiceProvider scope, IServiceProvider root, SchedulerAccess? role, string? policy, bool readOnly)
    {
        SchedulerRepository repository = new();
        repository.Bind(scheduler);

        IOptions<QuartzDashboardOptions> options = Options.Create(new QuartzDashboardOptions
        {
            OperationAuthorizationPolicy = policy,
            ReadOnly = readOnly,
        });

        TestAuthenticationStateProvider visitor = new() { User = Principal(role) };

        return new InProcessQuartzApiClient(
            repository,
            A.Fake<ISchedulerRegistry>(),
            options,
            A.Fake<IExecutionHistoryStore>(),
            scope,
            new SchedulerAuthorization(options, root.GetRequiredService<IAuthorizationService>(), visitor),
            new AttachedStores(new SchedulerWindowRegistry(), new SchedulerTargets()));
    }

    private static IScheduler FakeScheduler()
    {
        IScheduler scheduler = A.Fake<IScheduler>();
        A.CallTo(() => scheduler.SchedulerName).Returns(SchedulerName);
        return scheduler;
    }

    private static ClaimsPrincipal Principal(SchedulerAccess? role)
    {
        List<Claim> claims = [new Claim(ClaimTypes.Name, "visitor")];
        string? roleName = role switch
        {
            SchedulerAccess.View => "quartz-viewer",
            SchedulerAccess.Operate => "quartz-operator",
            SchedulerAccess.Administer => "quartz-admin",
            _ => null,
        };

        if (roleName is not null)
        {
            claims.Add(new Claim(ClaimTypes.Role, roleName));
        }

        return new ClaimsPrincipal(new ClaimsIdentity(claims, "test"));
    }

    private sealed record Harness(InProcessQuartzApiClient Client, IScheduler Scheduler, RecordingAuditor Auditor, RecordingLoggerProvider Logs, ToastService Toasts)
    {
        /// <summary>The first call to the scheduler that did work rather than read a property, or null for none.</summary>
        public string? ReachedTheScheduler()
        {
            return Fake.GetCalls(Scheduler)
                .Select(call => call.Method)
                .Where(method => !method.IsSpecialName)
                .Select(method => method.Name)
                .FirstOrDefault();
        }
    }

    /// <summary>An auditor registered as scoped, which keeps the operations it saw in its own instance.</summary>
    private sealed class ScopedAuditor : IOperatorActionAuditor
    {
        public List<string> Operations { get; } = [];

        public ValueTask<OperatorActionDecision> Authorize(OperatorAction action, CancellationToken cancellationToken = default)
        {
            Operations.Add(action.Operation);
            return new ValueTask<OperatorActionDecision>(OperatorActionDecision.Allow());
        }

        public ValueTask Record(OperatorAction action, OperatorActionOutcome outcome, CancellationToken cancellationToken = default)
        {
            Operations.Add(action.Operation);
            return ValueTask.CompletedTask;
        }
    }
}
