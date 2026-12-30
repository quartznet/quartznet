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

using Bunit;

using FakeItEasy;

using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;

using Quartz.Dashboard.Components.Pages;
using Quartz.Dashboard.Services;
using Quartz.Extensibility;
using Quartz.HttpApiContract;
using Quartz.Tests.AspNetCore.Dashboard.Support;

namespace Quartz.Tests.AspNetCore.Dashboard;

/// <summary>
/// The services behind the pages hold every read and every change to the policy that opens the dashboard, for the visitor
/// who is there at that moment. No page is drawn here: the services do not count on one going.
/// </summary>
public class OpeningPolicyServicesTest
{
    private const string Scheduler = "acme";

    private static readonly JobKeyDto Job = new("reports", "nightly");
    private static readonly TriggerKeyDto Trigger = new("reports", "nightly");

    private static readonly (string Member, Func<InProcessQuartzApiClient, Task> Call)[] Reads =
    [
        ("CountMisfires", async client => await client.CountMisfires(Scheduler, DateTimeOffset.UnixEpoch)),
        ("GetCalendar", async client => await client.GetCalendar(Scheduler, "holidays")),
        ("GetCalendarNames", async client => await client.GetCalendarNames(Scheduler)),
        ("GetExecution", async client => await client.GetExecution(Scheduler, "entry")),
        ("GetExecutionLimits", async client => await client.GetExecutionLimits(Scheduler)),
        ("GetFireInstanceLog", async client => await client.GetFireInstanceLog(Scheduler, new DashboardFireInstanceLogQuery { FireInstanceId = "fire-1" })),
        ("GetJobDetail", async client => await client.GetJobDetail(Scheduler, Job)),
        ("GetJobGroupPause", async client => await client.GetJobGroupPause(Scheduler, Job.Group)),
        ("GetJobHealth", async client => await client.GetJobHealth(Scheduler, new JobHealthQuery())),
        ("GetJobRunStatus", async client => await client.GetJobRunStatus(Scheduler, Job)),
        ("GetJobRunStatuses", async client => await client.GetJobRunStatuses(Scheduler, [Job])),
        ("GetScheduler", async client => await client.GetScheduler(Scheduler)),
        ("GetSchedulers", async client => await client.GetSchedulers()),
        ("GetTrigger", async client => await client.GetTrigger(Scheduler, Trigger)),
        ("GetTriggerGroupPause", async client => await client.GetTriggerGroupPause(Scheduler, Trigger.Group)),
        ("GetTriggerPause", async client => await client.GetTriggerPause(Scheduler, Trigger)),
        ("GetTriggerState", async client => await client.GetTriggerState(Scheduler, Trigger)),
        ("GetTriggersOfJob", async client => await client.GetTriggersOfJob(Scheduler, Job)),
        ("GetUpcomingFireTimes", async client => await client.GetUpcomingFireTimes(Scheduler, Trigger, 5)),
        ("IsTriggerDeclaredAtStartup", async client => await client.IsTriggerDeclaredAtStartup(Scheduler, Trigger)),
        ("QueryClusterNodes", async client => await client.QueryClusterNodes(Scheduler)),
        ("QueryExecutionStatistics", async client => await client.QueryExecutionStatistics(new ExecutionStatisticsQuery { SchedulerName = Scheduler })),
        ("QueryExecutions", async client => await client.QueryExecutions(new DashboardHistoryQuery { SchedulerName = Scheduler })),
        ("QueryFireInstances", async client => await client.QueryFireInstances(Scheduler, new DashboardFireInstanceQuery())),
        ("QueryJobExecutionStatistics", async client => await client.QueryJobExecutionStatistics(new JobExecutionStatisticsQuery { SchedulerName = Scheduler })),
        ("QueryJobGroups", async client => await client.QueryJobGroups(Scheduler, new DashboardGroupQuery())),
        ("QueryJobRunStatuses", async client => await client.QueryJobRunStatuses(new JobRunStatusQuery { SchedulerName = Scheduler })),
        ("QueryJobs", async client => await client.QueryJobs(Scheduler, new DashboardJobQuery())),
        ("QueryMisfires", async client => await client.QueryMisfires(new DashboardMisfireQuery { SchedulerName = Scheduler })),
        ("QueryTriggerGroups", async client => await client.QueryTriggerGroups(Scheduler, new DashboardGroupQuery())),
        ("QueryTriggerRunStatuses", async client => await client.QueryTriggerRunStatuses(new TriggerRunStatusQuery { SchedulerName = Scheduler })),
        ("QueryTriggers", async client => await client.QueryTriggers(Scheduler, new DashboardTriggerQuery())),
        ("QueryUpcomingFires", async client => await client.QueryUpcomingFires(Scheduler, new DashboardUpcomingFiresQuery { From = DateTimeOffset.UnixEpoch, To = DateTimeOffset.UnixEpoch.AddHours(1) })),
    ];

    private static IEnumerable<TestCaseData> Members()
    {
        return Calls().Select(static member => new TestCaseData(member.Member));
    }

    private static IEnumerable<(string Member, Func<InProcessQuartzApiClient, Task> Call)> Calls()
    {
        return Reads.Concat(ClientAccessSweepTest.Operations.Select(static operation => (operation.Member, operation.Call)));
    }

    [Test]
    public void EveryMemberOfTheClientIsHere()
    {
        Reads.Select(static read => read.Member)
            .Concat(ClientAccessSweepTest.Operations.Select(static operation => operation.Member.Split(',')[0]))
            .Distinct()
            .Should().BeEquivalentTo(typeof(IQuartzApiClient).GetMethods()
                .Where(static method => method.IsPublic && !method.IsStatic)
                .Select(static method => method.Name)
                .Distinct());
    }

    [TestCaseSource(nameof(Members))]
    public async Task NothingIsReadOrChangedForAVisitorThePolicyRefuses(string member)
    {
        Func<InProcessQuartzApiClient, Task> call = Calls().Single(candidate => candidate.Member == member).Call;
        await using Circuit circuit = await Circuit.Open(HostCircuit.Admin);
        (await circuit.IsRefused(call)).Should().BeFalse("the page was opened for this visitor");
        Fake.ClearRecordedCalls(circuit.Scheduler);

        circuit.Report(HostCircuit.Anonymous);

        (await circuit.IsRefused(call)).Should().BeTrue();
        Fake.GetCalls(circuit.Scheduler).Where(static call => !call.Method.IsSpecialName).Should().BeEmpty();

        circuit.Report(HostCircuit.Admin);

        (await circuit.IsRefused(call)).Should().BeFalse();
    }

    /// <summary>With the policies for a scheduler and an operation set, the one that opens the dashboard still comes first.</summary>
    [Test]
    public async Task TheOtherPoliciesDoNotStandInForIt()
    {
        await using Circuit circuit = await Circuit.Open(HostCircuit.Admin, configure: static options =>
        {
            options.SchedulerAuthorizationPolicy = "everyone";
            options.OperationAuthorizationPolicy = "everyone";
        });
        await circuit.Client.PauseAll(Scheduler);

        circuit.Report(HostCircuit.SignedIn);

        Func<Task> pause = async () => await circuit.Client.PauseAll(Scheduler);
        Func<Task> read = async () => await circuit.Client.GetScheduler(Scheduler);
        await pause.Should().ThrowAsync<UnauthorizedAccessException>().WithMessage("Not authorized to open the Quartz.NET dashboard.");
        await read.Should().ThrowAsync<UnauthorizedAccessException>().WithMessage("Not authorized to open the Quartz.NET dashboard.");
    }

    /// <summary>In the dashboard's own document the visitor it was sent to is not asked about, and whoever comes next is.</summary>
    [Test]
    public async Task TheDocumentsAnswerIsAboutItsVisitorAlone()
    {
        await using Circuit circuit = await Circuit.Open(
            HostCircuit.Admin,
            sentTo: HostCircuit.Admin,
            policy: static policy => policy.RequireAssertion(static context => context.Resource is Microsoft.AspNetCore.Http.HttpContext));
        await circuit.Client.PauseAll(Scheduler);

        circuit.Report(HostCircuit.Visitor("admin", HostCircuit.Role));
        await circuit.Client.PauseAll(Scheduler);

        circuit.Report(HostCircuit.Anonymous);
        circuit.Report(HostCircuit.Admin);

        Func<Task> pause = async () => await circuit.Client.PauseAll(Scheduler);
        await pause.Should().ThrowAsync<UnauthorizedAccessException>("the visitor the document was sent to has left since");
    }

    /// <summary>A page can make a dozen reads a second, and a policy can read a database.</summary>
    [Test]
    public async Task ThePolicyIsAskedOnceForEachVisitorReported()
    {
        int asked = 0;
        await using Circuit circuit = await Circuit.Open(HostCircuit.Admin, policy: policy => policy.RequireAssertion(async _ =>
        {
            Interlocked.Increment(ref asked);
            await Task.Yield();
            return true;
        }));
        asked.Should().Be(1);

        circuit.Report(HostCircuit.Admin);
        await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => circuit.Client.GetSchedulers().AsTask()));

        asked.Should().Be(2);
    }

    /// <summary>A visitor who is reported while the policy is asked is the one the call is for.</summary>
    [Test]
    public async Task AnAnswerAboutSomebodyWhoLeftIsNotUsed()
    {
        TaskCompletionSource<bool>? membership = null;
        await using Circuit circuit = await Circuit.Open(HostCircuit.Admin, policy: policy => policy.RequireAssertion(context =>
            context.User.IsInRole(HostCircuit.Role) ? membership?.Task ?? Task.FromResult(true) : Task.FromResult(false)));
        membership = new TaskCompletionSource<bool>();
        circuit.Report(HostCircuit.Admin);
        Task pause = circuit.Client.PauseAll(Scheduler).AsTask();
        pause.IsCompleted.Should().BeFalse();

        circuit.Report(HostCircuit.Anonymous);
        membership.SetResult(true);

        await FluentActions.Awaiting(() => pause).Should().ThrowAsync<UnauthorizedAccessException>();
        Fake.GetCalls(circuit.Scheduler).Where(static call => !call.Method.IsSpecialName).Should().BeEmpty();
    }

    /// <summary>A visitor can be reported each time the policy is asked. That it is the same one leaves the answer as it is.</summary>
    [Test]
    public async Task ASameVisitorReportedMeanwhileLeavesTheAnswer()
    {
        int asked = 0;
        Action report = static () => { };
        await using Circuit circuit = await Circuit.Open(HostCircuit.Admin, policy: policy => policy.RequireAssertion(_ =>
        {
            if (++asked < 300)
            {
                report();
            }

            return true;
        }));
        report = () => circuit.Report(HostCircuit.Admin);
        report();
        asked = 0;

        await circuit.Client.PauseAll(Scheduler);

        asked.Should().Be(1);
    }

    /// <summary>No answer is about a visitor who is somebody else by the time it is there, and the question ends.</summary>
    [Test]
    public async Task AVisitorWhoChangesWithEveryQuestionIsRefused()
    {
        int asked = 0;
        Action report = static () => { };
        await using Circuit circuit = await Circuit.Open(HostCircuit.Admin, policy: policy => policy.RequireAssertion(_ =>
        {
            if (++asked < 300)
            {
                report();
            }

            return true;
        }));
        report = () => circuit.Report(HostCircuit.Visitor(Guid.NewGuid().ToString(), HostCircuit.Role));
        report();
        asked = 0;
        Func<Task> pause = async () => await circuit.Client.PauseAll(Scheduler);

        await pause.Should().ThrowAsync<UnauthorizedAccessException>();

        asked.Should().BeLessThan(20);
    }

    /// <summary>A policy that could not answer is asked again by the next read, rather than remembered.</summary>
    [Test]
    public async Task AQuestionThatFailedIsAskedAgain()
    {
        bool failing = false;
        await using Circuit circuit = await Circuit.Open(HostCircuit.Admin, policy: policy => policy.RequireAssertion(_ => failing ? throw new TimeoutException() : true));
        failing = true;
        circuit.Report(HostCircuit.Admin);
        Func<Task> read = async () => await circuit.Client.GetSchedulers();
        await read.Should().ThrowAsync<TimeoutException>();

        failing = false;

        await read.Should().NotThrowAsync();
    }

    /// <summary>Outside a circuit nobody opened the dashboard, and Blazor's provider knows no visitor to ask about.</summary>
    [Test]
    public async Task OutsideACircuitTheClientAsksNothing()
    {
        await using Circuit circuit = await Circuit.Open(visitor: null);
        Func<Task> visitor = () => circuit.Services.GetRequiredService<AuthenticationStateProvider>().GetAuthenticationStateAsync();
        await visitor.Should().ThrowAsync<InvalidOperationException>();

        await circuit.Client.PauseAll(Scheduler);
        (await circuit.Client.GetSchedulers()).Should().NotBeNull();
    }

    /// <summary>An application may read through the client on a page of its own, which has its own authorization.</summary>
    [Test]
    public async Task ACircuitThatNeverOpenedTheDashboardAsksNothing()
    {
        await using Circuit circuit = await Circuit.Open(visitor: null);
        circuit.Report(HostCircuit.SignedIn);

        await circuit.Client.PauseAll(Scheduler);
    }

    [Test]
    public async Task TheActionLogIsReadForWhoeverIsThere()
    {
        await using Circuit circuit = await Circuit.Open(HostCircuit.Admin);
        DashboardActionLog log = circuit.Services.GetRequiredService<DashboardActionLog>();
        log.Record(Scheduler, "PauseAll", Scheduler, succeeded: true);
        (await log.ReadLatest(Scheduler, via: null, 10)).Should().ContainSingle();

        circuit.Report(HostCircuit.Anonymous);

        (await log.ReadLatest(Scheduler, via: null, 10)).Should().BeEmpty();
    }

    [Test]
    public async Task ATextIsCopiedForWhoeverIsThere()
    {
        await using Circuit circuit = await Circuit.Open(HostCircuit.Admin);
        using BunitContext browser = new();
        browser.JSInterop.Mode = JSRuntimeMode.Loose;
        browser.JSInterop.Setup<bool>("quartzDashboardClipboard.copyText", _ => true).SetResult(true);
        DashboardScript script = new(browser.Services.GetRequiredService<IJSRuntime>(), circuit.Services.GetRequiredService<PageAuthorization>());
        (await script.CopyText("reports.nightly")).Should().BeTrue();

        circuit.Report(HostCircuit.Anonymous);

        (await script.CopyText("reports.weekly")).Should().BeFalse();
        browser.JSInterop.Invocations["quartzDashboardClipboard.copyText"].Should().ContainSingle();
    }

    /// <summary>The controls a page renders come from kept answers, which are about one visitor.</summary>
    [Test]
    public async Task TheControlsAreForWhoeverIsThere()
    {
        await using Circuit circuit = await Circuit.Open(
            HostCircuit.Visitor("operator", HostCircuit.Role, "operator"),
            configure: static options => options.OperationAuthorizationPolicy = "operators");
        SchedulerAuthorization authorization = circuit.Services.GetRequiredService<SchedulerAuthorization>();
        await authorization.LoadOperations(Scheduler);
        authorization.Allows(Scheduler, SchedulerRoutes.PauseAll).Should().BeTrue();

        circuit.Report(HostCircuit.Admin);
        await authorization.LoadOperations(Scheduler);

        authorization.Allows(Scheduler, SchedulerRoutes.PauseAll).Should().BeFalse();
    }

    /// <summary>The application's container with a scheduler in it, and the services of one circuit.</summary>
    private sealed class Circuit : IAsyncDisposable
    {
        private readonly WebApplication app;
        private readonly AsyncServiceScope scope;

        private Circuit(WebApplication app, IScheduler scheduler)
        {
            this.app = app;
            Scheduler = scheduler;
            scope = app.Services.CreateAsyncScope();
        }

        public IScheduler Scheduler { get; }

        public IServiceProvider Services => scope.ServiceProvider;

        public InProcessQuartzApiClient Client => (InProcessQuartzApiClient) Services.GetRequiredService<IQuartzApiClient>();

        /// <param name="visitor">For whom a page is opened, or nobody, and then none is.</param>
        /// <param name="sentTo">Whom the dashboard's own document was sent to, where it is the one that opened the page.</param>
        /// <param name="policy">What opens the dashboard: the role, unless this says otherwise.</param>
        /// <param name="configure">Configures the dashboard further.</param>
        public static async Task<Circuit> Open(
            ClaimsPrincipal? visitor,
            ClaimsPrincipal? sentTo = null,
            Action<AuthorizationPolicyBuilder>? policy = null,
            Action<QuartzDashboardOptions>? configure = null)
        {
            WebApplicationBuilder builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Services
                .AddAuthentication(TestAuthenticationHandler.SchemeName)
                .AddScheme<AuthenticationSchemeOptions, TestAuthenticationHandler>(TestAuthenticationHandler.SchemeName, null);
            builder.Services.AddAuthorizationBuilder()
                .AddPolicy(HostCircuit.Policy, policy ?? (static policy => policy.RequireRole(HostCircuit.Role)))
                .AddPolicy("everyone", static policy => policy.RequireAssertion(static _ => true))
                .AddPolicy("operators", static policy => policy.RequireAssertion(static context =>
                    context.Resource is SchedulerResource { Access: SchedulerAccess.View } || context.User.IsInRole("operator")));
            builder.Services.AddQuartz();
            builder.Services.AddQuartzDashboard(options =>
            {
                options.AuthorizationPolicy = HostCircuit.Policy;
                configure?.Invoke(options);
            });

            WebApplication app = builder.Build();
            app.UseAntiforgery();
            app.MapQuartzDashboard();
            await app.StartAsync();

            IScheduler scheduler = A.Fake<IScheduler>();
            A.CallTo(() => scheduler.SchedulerName).Returns(OpeningPolicyServicesTest.Scheduler);
            app.Services.GetRequiredService<ISchedulerRepository>().Bind(scheduler);

            Circuit circuit = new(app, scheduler);
            if (visitor is not null)
            {
                PageAuthorization opening = circuit.Services.GetRequiredService<PageAuthorization>();
                opening.StartsFor(sentTo is null ? null : VisitorIdentity.Of(sentTo));
                circuit.Report(visitor);
                (await opening.Admits(typeof(Jobs))).Admitted.Should().BeTrue();
            }

            return circuit;
        }

        public void Report(ClaimsPrincipal visitor)
        {
            ((IHostEnvironmentAuthenticationStateProvider) Services.GetRequiredService<AuthenticationStateProvider>())
                .SetAuthenticationState(Task.FromResult(new AuthenticationState(visitor)));
        }

        public async Task<bool> IsRefused(Func<InProcessQuartzApiClient, Task> call)
        {
            try
            {
                await call(Client);
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                return true;
            }
            catch (Exception)
            {
                // The fake scheduler answers with defaults that some members cannot use: the call got past the policy.
                return false;
            }
        }

        public async ValueTask DisposeAsync()
        {
            await scope.DisposeAsync();
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }
}
