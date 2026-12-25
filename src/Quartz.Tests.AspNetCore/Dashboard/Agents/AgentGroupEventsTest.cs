using System.Collections.Concurrent;
using System.Text.Json.Serialization;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.SignalR;

using Quartz.Configuration;
using Quartz.Dashboard.Services;
using Quartz.Extensibility;
using Quartz.HttpApiContract;

namespace Quartz.Tests.AspNetCore.Dashboard.Agents;

/// <summary>
/// A paused or resumed group, streamed by an agent to a dashboard that reads the event and to one built
/// before it.
/// </summary>
public sealed class AgentGroupEventsTest
{
    [Test]
    public async Task ADashboardThatReadsTheKindsIsSentThem()
    {
        await using AgentDashboard dashboard = await AgentDashboard.Start();
        AgentWorker worker = await dashboard.StartAgent("w1");
        ISchedulerEventSource source = SchedulerEventLookup.For(dashboard.App.Services, worker.Key)!;

        using CancellationTokenSource subscription = new(TimeSpan.FromSeconds(30));
        await using IAsyncEnumerator<SchedulerEvent> events = source
            .Subscribe(worker.Scheduler.SchedulerName, subscription.Token)
            .GetAsyncEnumerator(CancellationToken.None);
        Task<bool> reading = events.MoveNextAsync().AsTask();
        await Eventually.Until(() => worker.Broker.HasSubscribers(worker.Scheduler.SchedulerName));

        await worker.Scheduler.PauseAll();

        (await reading).Should().BeTrue("the dashboard said it reads the kind");
        events.Current.Kind.Should().Be(SchedulerEventKind.TriggersPaused);
        events.Current.Group.Should().BeNull("everything was paused");
    }

    /// <summary>
    /// SignalR ends a client's stream at the first item the hub cannot bind, and nothing opens it again while
    /// the page watches, so a kind an older dashboard does not know must not be sent to it.
    /// </summary>
    [Test]
    public async Task ADashboardOlderThanTheKindsKeepsItsStream()
    {
        OlderDashboardHub.Received.Clear();
        await using AgentDashboard dashboard = await AgentDashboard.Start(
            configureApp: app => app.MapHub<OlderDashboardHub>("/older/agents"));

        AgentWorker worker = await dashboard.StartAgent(
            "w1",
            options => options.Endpoint = new Uri(dashboard.HubUri, "/older/agents"),
            waitUntilRegistered: false);
        await Eventually.Until(() => worker.Plugin.Connection?.IsRegistered == true
            && worker.Broker.HasSubscribers(worker.Scheduler.SchedulerName));

        TriggerKey trigger = new("at-midnight", "reports");
        await worker.Scheduler.ScheduleJob(
            JobBuilder.Create<DashboardAgentTest.RecordingJob>().WithIdentity("nightly", "billing").Build(),
            TriggerBuilder.Create().WithIdentity(trigger).StartAt(DateTimeOffset.UtcNow.AddYears(1)).Build());

        await worker.Scheduler.PauseTriggerGroups(GroupMatcher<TriggerKey>.GroupEquals("reports"));
        await worker.Scheduler.ResumeTriggerGroups(GroupMatcher<TriggerKey>.GroupEquals("reports"));
        await worker.Scheduler.PauseJobGroups(GroupMatcher<JobKey>.GroupEquals("billing"));
        await worker.Scheduler.ResumeJobGroups(GroupMatcher<JobKey>.GroupEquals("billing"));
        await worker.Scheduler.PauseTrigger(trigger);

        await Eventually.Until(() => OlderDashboardHub.Received.Contains(OlderEventKind.TriggerPaused));

        // The agent dials while its scheduler is still starting, so the end of the start is streamed too when
        // the stream opens before it.
        OlderDashboardHub.Received.Where(kind => kind != OlderEventKind.SchedulerStateChanged).Should().Equal([OlderEventKind.TriggerPaused],
            "the stream survived the four events before it, which this dashboard cannot read");
    }

    /// <summary>
    /// The part of a 4.10 dashboard's hub that matters here: it states no event kinds, and binds the stream to
    /// 4.10's enum, which is without the new ones.
    /// </summary>
    internal sealed class OlderDashboardHub : Hub
    {
        public static readonly ConcurrentQueue<OlderEventKind> Received = new();

        public async Task<AgentRegistered> Register(AgentRegistration registration)
        {
            await Clients.Caller.SendAsync(AgentProtocol.Watch, true);
            return new AgentRegistered
            {
                Accepted = true,
                MaxMessageBytes = 1024 * 1024,
                HeartbeatInterval = TimeSpan.FromSeconds(15),
                OfflineAfterMissedHeartbeats = 3
            };
        }

        public async Task Events(IAsyncEnumerable<OlderEvent> events)
        {
            await foreach (OlderEvent read in events.WithCancellation(Context.ConnectionAborted))
            {
                Received.Enqueue(read.Kind);
            }
        }

        public Task Unregister() => Clients.Caller.SendAsync(AgentProtocol.Watch, false);
    }

    internal sealed record OlderEvent
    {
        public OlderEventKind Kind { get; init; }
    }

    /// <summary>
    /// Every kind 4.10 has: one missing here would end the stream over an event a 4.10 dashboard reads.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter<OlderEventKind>))]
    internal enum OlderEventKind
    {
        JobExecuting,
        JobExecuted,
        TriggerFired,
        TriggerCompleted,
        TriggerMisfired,
        TriggerPaused,
        TriggerResumed,
        JobPaused,
        JobResumed,
        JobInterrupted,
        TriggerInError,
        SchedulerStateChanged,
        SchedulerError,
        Heartbeat
    }
}
