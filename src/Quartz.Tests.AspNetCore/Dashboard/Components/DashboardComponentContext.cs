using Bunit;
using Bunit.TestDoubles;

using FakeItEasy;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Endpoints;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

using Quartz.Dashboard.Components;
using Quartz.Dashboard.Services;
using Quartz.Extensibility;
using Quartz.Tests.AspNetCore.Dashboard.Support;
using Quartz.Tests.AspNetCore.Support;

namespace Quartz.Tests.AspNetCore.Dashboard.Components;

/// <summary>
/// A bUnit context carrying everything the dashboard's components inject, so a page can be rendered by
/// naming it and nothing else.
/// </summary>
/// <remarks>
/// <para>
/// The data source is a fake <see cref="IQuartzApiClient" /> answering with the DTOs in
/// <see cref="TestData.Dashboard" />; the rest are the real services, because they are the ones the
/// pages actually talk to and they are cheap. bUnit supplies the navigation manager and the JavaScript
/// runtime.
/// </para>
/// <para>
/// The time zone is pinned to UTC: <see cref="SchedulerState" /> formats every timestamp in the
/// selected zone, which otherwise is the machine's and makes rendered text machine-dependent.
/// </para>
/// </remarks>
internal sealed class DashboardComponentContext : BunitContext
{
    /// <param name="configure">Configures the dashboard's options, as an application would.</param>
    /// <param name="registerEventSource">
    /// Whether the container holds an event stream at all. <see langword="false" /> is an application that
    /// registered its own <see cref="IQuartzApiClient" /> without calling <c>AddQuartzDashboard()</c>, which
    /// the Live Logs page has something to say about.
    /// </param>
    /// <param name="remoteEventSourceFor">
    /// The scheduler whose events come from another process, keyed by its name the way
    /// <c>AddQuartzHttpClient</c> registers its target's reader. Named here rather than added later because
    /// bUnit freezes its services the first time one is resolved.
    /// </param>
    /// <param name="rememberedScheduler">
    /// The key the browser's <c>qz_scheduler</c> cookie carries, or <see langword="null" /> for a visit with
    /// no cookie — which is what the fake request every other case renders under says.
    /// </param>
    /// <param name="requestCookies">
    /// More of the request's <c>Cookie</c> header, as the browser sends it, for a case about the display preferences
    /// a page is painted with. A context given some leaves the time zone to them rather than pinning it to UTC.
    /// </param>
    /// <param name="historyInProcessMemory">
    /// What the client says when asked whether a scheduler's history is kept in this process's memory, which only the
    /// in-process client can say; <see langword="null" />, a client that cannot say, as the fake alone is.
    /// </param>
    /// <param name="services">
    /// More registrations, made before anything is read from the container, which bunit refuses after the first read.
    /// </param>
    public DashboardComponentContext(
        Action<QuartzDashboardOptions>? configure = null,
        bool registerEventSource = true,
        string? remoteEventSourceFor = null,
        string? rememberedScheduler = null,
        string? requestCookies = null,
        bool? historyInProcessMemory = null,
        Action<IServiceCollection>? services = null)
    {
        Options = new QuartzDashboardOptions();
        configure?.Invoke(Options);

        Api = A.Fake<IQuartzApiClient>();
        Events = new FakeSchedulerEventSource();

        // KeyBadge copies a key to the clipboard through JS interop, so a strict runtime would fail
        // every page that lists one for a call no test is about.
        JSInterop.Mode = JSRuntimeMode.Loose;

        // Nothing is authorized against until a test sets QuartzDashboardOptions.SchedulerAuthorizationPolicy:
        // with it unset, SchedulerAuthorization answers "yes" without asking either of these, which is what
        // keeps every test that is about something else unaffected.
        AuthorizationService = new TestSchedulerAuthorizationService();
        AuthenticationState = new TestAuthenticationStateProvider();

        Services.AddSingleton(historyInProcessMemory is { } inMemory ? HistoryScopedClient.Over(Api, inMemory) : Api);

        // The clock the History and Job Detail pages measure their chart's window on, so a case can say which
        // instant "the last 24 hours" ends at.
        Clock = new FakeTimeProvider(new DateTimeOffset(2026, 10, 5, 14, 23, 0, TimeSpan.Zero));
        Services.AddSingleton<TimeProvider>(Clock);

        // The process's event stream, which is what the Live Logs page reads for a scheduler this container
        // runs. A context told of a scheduler somewhere else holds a keyed one beside it, which is what the
        // page reads instead for that name.
        if (registerEventSource)
        {
            Services.AddSingleton<ISchedulerEventSource>(Events);
        }

        if (remoteEventSourceFor is not null)
        {
            RemoteEvents = new FakeSchedulerEventSource();
            Services.AddKeyedSingleton<ISchedulerEventSource>(remoteEventSourceFor, RemoteEvents);
        }

        Services.AddSingleton(Microsoft.Extensions.Options.Options.Create(Options));

        // The history's bounds, which a page that names a history window reads: in an application they are
        // ExecutionHistoryOptions, with any dashboard setting already written onto them.
        HistoryOptions = new ExecutionHistoryOptions();
        Services.AddSingleton(Microsoft.Extensions.Options.Options.Create(HistoryOptions));

        // The request the page was rendered for, which is where the cookies come from. A case about the
        // remembered scheduler or the display preferences supplies one carrying them; every other case renders
        // under a fake whose cookies are blank.
        List<string> cookies = [];
        if (rememberedScheduler is not null)
        {
            cookies.Add(SchedulerState.SchedulerCookieName + "=" + Uri.EscapeDataString(rememberedScheduler));
        }

        if (requestCookies is not null)
        {
            cookies.Add(requestCookies);
        }

        if (cookies.Count == 0)
        {
            Services.AddSingleton(A.Fake<IHttpContextAccessor>());
        }
        else
        {
            DefaultHttpContext request = new();
            request.Request.Headers.Cookie = string.Join("; ", cookies);
            Services.AddSingleton<IHttpContextAccessor>(new FixedHttpContextAccessor(request));
        }

        // What a prerender hands the circuit, which the layout takes its display preferences from. Added before
        // anything is resolved, since that freezes the container.
        PersistentState = AddBunitPersistentComponentState();

        Services.AddSingleton<IAuthorizationService>(AuthorizationService);
        Services.AddSingleton<AuthenticationStateProvider>(AuthenticationState);
        Services.AddSingleton<SchedulerState>();
        Services.AddSingleton<SchedulerAuthorization>();

        // What a page asks before it starts. Every page is mapped and no policy says anything here, so every page opens.
        Services.AddSingleton<EndpointDataSource>(new DefaultEndpointDataSource(typeof(QuartzDashboardApp).Assembly.GetTypes()
            .Where(static type => type.IsSubclassOf(typeof(DashboardPage)))
            .Select(static type => new Endpoint(requestDelegate: null, new EndpointMetadataCollection(new ComponentTypeMetadata(type)), type.Name))));
        Services.AddSingleton<IAuthorizationPolicyProvider>(new DefaultAuthorizationPolicyProvider(
            Microsoft.Extensions.Options.Options.Create(new AuthorizationOptions())));
        Services.AddSingleton<PageAuthorization>();
        Services.AddSingleton<ToastService>();
        Services.AddSingleton<DashboardScript>();
        Services.AddSingleton<DashboardActionLogService>();
        Services.AddSingleton<DashboardActionLog>();

        // The reads whose answer is a shape rather than a number: a page and a limits snapshot. Every
        // test that overrides one of these does so with its own A.CallTo, which wins; what these are for
        // is the tests that are about something else, so that a component reading one gets an honest
        // empty answer rather than whatever a dummy would have invented.
        A.CallTo(() => Api.GetExecutionLimits(A<string>._, A<CancellationToken>._))
            .Returns(new ExecutionLimitsDto([]));
        A.CallTo(() => Api.QueryFireInstances(A<string>._, A<DashboardFireInstanceQuery>._, A<CancellationToken>._))
            .Returns(new PagedResult<FireInstanceDto>([], HasMore: false, TotalCount: 0));
        A.CallTo(() => Api.QueryTriggerGroups(A<string>._, A<DashboardGroupQuery>._, A<CancellationToken>._))
            .Returns(new PagedResult<TriggerGroupDto>([], HasMore: false, TotalCount: 0));
        A.CallTo(() => Api.QueryJobGroups(A<string>._, A<DashboardGroupQuery>._, A<CancellationToken>._))
            .Returns(new PagedResult<JobGroupDto>([], HasMore: false, TotalCount: 0));
        A.CallTo(() => Api.QueryExecutions(A<DashboardHistoryQuery>._, A<CancellationToken>._))
            .Returns(new PagedResult<DashboardHistoryEntry>([], HasMore: false, TotalCount: 0));
        A.CallTo(() => Api.QueryMisfires(A<DashboardMisfireQuery>._, A<CancellationToken>._))
            .Returns(new PagedResult<DashboardMisfireEntry>([], HasMore: false, TotalCount: 0));
        A.CallTo(() => Api.CountMisfires(A<string>._, A<DateTimeOffset>._, A<CancellationToken>._))
            .Returns(0);

        // The pauses that carry a reason answer through the reasonless members, as the default interface
        // members do for a data source written against 4.2, so a case about what a pause did still sees
        // the call it always saw. A case about the reason asserts on the *With member itself.
        A.CallTo(() => Api.PauseTriggerWith(A<string>._, A<TriggerKeyDto>._, A<PauseDetails>._, A<CancellationToken>._))
            .CallsBaseMethod();
        A.CallTo(() => Api.PauseJobWith(A<string>._, A<JobKeyDto>._, A<PauseDetails>._, A<CancellationToken>._))
            .CallsBaseMethod();
        A.CallTo(() => Api.PauseAllWith(A<string>._, A<PauseDetails>._, A<CancellationToken>._))
            .CallsBaseMethod();
        A.CallTo(() => Api.PauseTriggersWith(A<string>._, A<IReadOnlyCollection<TriggerKeyDto>>._, A<PauseDetails>._, A<CancellationToken>._))
            .CallsBaseMethod();
        A.CallTo(() => Api.PauseJobsWith(A<string>._, A<IReadOnlyCollection<JobKeyDto>>._, A<PauseDetails>._, A<CancellationToken>._))
            .CallsBaseMethod();

        // A data source that keeps no per-job run status, as the default interface members report, so the
        // pages that show one leave it out unless a case is about it.
        A.CallTo(() => Api.GetJobRunStatus(A<string>._, A<JobKeyDto>._, A<CancellationToken>._))
            .CallsBaseMethod();
        A.CallTo(() => Api.GetJobRunStatuses(A<string>._, A<IReadOnlyCollection<JobKeyDto>>._, A<CancellationToken>._))
            .CallsBaseMethod();
        A.CallTo(() => Api.QueryJobRunStatuses(A<JobRunStatusQuery>._, A<CancellationToken>._))
            .CallsBaseMethod();
        A.CallTo(() => Api.QueryTriggerRunStatuses(A<TriggerRunStatusQuery>._, A<CancellationToken>._))
            .CallsBaseMethod();

        // Nor says which jobs need attention (#4502), as a source written before 4.10 cannot: the Overview reads the
        // failing jobs the 4.9 way, and the job pages leave the health out, unless a case is about it.
        A.CallTo(() => Api.GetJobHealth(A<string>._, A<JobHealthQuery>._, A<CancellationToken>._))
            .CallsBaseMethod();

        // Nor counts runs over time, so the pages leave the chart out and the History page's stat cards stay
        // over the page, unless a case is about the chart.
        A.CallTo(() => Api.QueryExecutionStatistics(A<ExecutionStatisticsQuery>._, A<CancellationToken>._))
            .CallsBaseMethod();

        // Nor ranks jobs by their runs, as a source written before 4.11 cannot.
        A.CallTo(() => Api.QueryJobExecutionStatistics(A<JobExecutionStatisticsQuery>._, A<CancellationToken>._))
            .CallsBaseMethod();

        // And no pause recorded anything, rather than the dummy record a fake would invent.
        A.CallTo(() => Api.GetTriggerPause(A<string>._, A<TriggerKeyDto>._, A<CancellationToken>._))
            .Returns(new ValueTask<PauseInfo?>((PauseInfo?) null));
        A.CallTo(() => Api.GetJobGroupPause(A<string>._, A<string>._, A<CancellationToken>._))
            .Returns(new ValueTask<PauseInfo?>((PauseInfo?) null));
        A.CallTo(() => Api.GetTriggerGroupPause(A<string>._, A<string>._, A<CancellationToken>._))
            .Returns(new ValueTask<PauseInfo?>((PauseInfo?) null));

        // And no calendar by any name, which the in-process client answers as not found. A dummy calendar
        // excludes every time, and the Trigger Detail page's cron preview would walk it to the end of the
        // cron year range looking for one it includes.
        A.CallTo(() => Api.GetCalendar(A<string>._, A<string>._, A<CancellationToken>._))
            .Throws((string schedulerName, string calendarName, CancellationToken _) =>
                new KeyNotFoundException($"Calendar '{calendarName}' was not found in scheduler '{schedulerName}'."));

        services?.Invoke(Services);

        SchedulerState = Services.GetRequiredService<SchedulerState>();
        if (requestCookies is null)
        {
            SchedulerState.SelectedTimeZoneId = TimeZoneInfo.Utc.Id;
        }
        Toasts = Services.GetRequiredService<ToastService>();
        ActionLog = Services.GetRequiredService<DashboardActionLog>();
    }

    /// <summary>
    /// A context with a scheduler, for a case about the time between an address a page writes and the browser's answer,
    /// which bUnit's own navigation gives at once.
    /// </summary>
    public static DashboardComponentContext OnALateBrowser(string relativeUri, out LateNavigationManager browser)
    {
        LateNavigationManager late = new("http://localhost/", "http://localhost" + relativeUri);
        browser = late;
        return new DashboardComponentContext(services: services => services.AddSingleton<NavigationManager>(late)).WithScheduler();
    }

    public IQuartzApiClient Api { get; }

    /// <summary>The pages' clock: 14:23 UTC on 5 October 2026 until a case moves it.</summary>
    public FakeTimeProvider Clock { get; }

    public TestSchedulerAuthorizationService AuthorizationService { get; }

    public TestAuthenticationStateProvider AuthenticationState { get; }

    /// <summary>
    /// The stream this process's schedulers publish into, which a test pushes events onto.
    /// </summary>
    public FakeSchedulerEventSource Events { get; }

    /// <summary>
    /// The stream of the scheduler this context was told runs in another process, or <see langword="null" />
    /// when it was told of none.
    /// </summary>
    /// <remarks>
    /// Which source answers is the thing several tests are about: a page that read the process's own stream
    /// for a remote scheduler would be showing another scheduler's events.
    /// </remarks>
    public FakeSchedulerEventSource? RemoteEvents { get; }

    public QuartzDashboardOptions Options { get; }

    /// <summary>
    /// The bounds the history is kept under, as the container resolves them.
    /// </summary>
    public ExecutionHistoryOptions HistoryOptions { get; }

    /// <summary>
    /// The persisted component state: what a case persists here before rendering is what a circuit starts from, and
    /// what the components persist when it is triggered is what a prerender would hand on.
    /// </summary>
    public BunitPersistentComponentState PersistentState { get; }

    public SchedulerState SchedulerState { get; }

    public ToastService Toasts { get; }

    public DashboardActionLog ActionLog { get; }

    /// <summary>
    /// Puts the browser on <paramref name="relativeUri" /> before a page is rendered, which is the only
    /// way to supply a <c>[SupplyParameterFromQuery]</c> parameter — the pages read their filters and
    /// their page number from the query string, so that a filtered listing is a link someone can share.
    /// </summary>
    public DashboardComponentContext Navigate(string relativeUri)
    {
        Services.GetRequiredService<NavigationManager>().NavigateTo(relativeUri);
        return this;
    }

    /// <summary>
    /// Where the browser is now, which is what a page writing its filters into the query string moves.
    /// </summary>
    public string CurrentUri => Services.GetRequiredService<NavigationManager>().Uri;

    /// <summary>
    /// Turns the per-scheduler policy on and says which schedulers the visitor passes for. Every other
    /// scheduler is one they may not see.
    /// </summary>
    public DashboardComponentContext WithSchedulerPolicy(params string[] allowedSchedulers)
    {
        Options.SchedulerAuthorizationPolicy = SchedulerPolicyName;
        foreach (string schedulerName in allowedSchedulers)
        {
            AuthorizationService.Allowed.Add(schedulerName);
        }

        return this;
    }

    /// <summary>
    /// The policy name <see cref="WithSchedulerPolicy" /> configures, which is what the dashboard is
    /// expected to pass to <c>IAuthorizationService</c>.
    /// </summary>
    public const string SchedulerPolicyName = "SchedulerOwner";

    /// <summary>
    /// Configures <see cref="QuartzDashboardOptions.OperationAuthorizationPolicy" /> and gives the visitor
    /// <paramref name="role" /> under it — or no role at all.
    /// </summary>
    public DashboardComponentContext WithOperatorRole(SchedulerAccess? role)
    {
        Options.OperationAuthorizationPolicy = TestSchedulerAuthorizationService.OperationPolicyName;
        AuthorizationService.Role = role;
        return this;
    }

    /// <summary>
    /// Points the pages at a scheduler that exists and is running, which is what all but the
    /// no-scheduler-selected tests want.
    /// </summary>
    /// <param name="origin">
    /// Where the scheduler is. <see cref="SchedulerOrigin.Remote" /> is one in another process, which
    /// several pages say something about: its live events are not streamed here, and its history is kept
    /// where it runs.
    /// </param>
    /// <param name="target">
    /// The target the scheduler is reached through, which with <paramref name="schedulerName" /> makes
    /// the key the pages address it by; <see langword="null" /> for a scheduler of this process.
    /// </param>
    /// <param name="members">A cluster's member targets.</param>
    public DashboardComponentContext WithScheduler(
        string schedulerName = TestData.SchedulerName,
        SchedulerStatus status = SchedulerStatus.Running,
        bool clustered = false,
        bool persistent = false,
        SchedulerOrigin origin = SchedulerOrigin.Container,
        string? target = null,
        string[]? members = null,
        string[]? served = null,
        string[]? refused = null)
    {
        SchedulerHeaderDto header = TestData.Dashboard.SchedulerHeader(schedulerName, status, origin, target, members);

        A.CallTo(() => Api.GetSchedulers(A<CancellationToken>._))
            .Returns(new List<SchedulerHeaderDto> { header });
        A.CallTo(() => Api.GetScheduler(header.Key, A<CancellationToken>._))
            .Returns(TestData.Dashboard.SchedulerDetail(status, schedulerName, clustered, persistent) with
            {
                ServedExecutionGroups = served ?? [],
                RefusedExecutionGroups = refused ?? [],
            });

        SchedulerState.ActiveSchedulerName = header.Key;
        return this;
    }

    /// <summary>The calls of one JavaScript function, in order.</summary>
    public List<JSRuntimeInvocation> Invoked(string identifier)
    {
        return JSInterop.Invocations.Where(invocation => invocation.Identifier == identifier).ToList();
    }

    /// <summary>The ids of the elements <c>FocusAsync</c> was asked to focus, in order.</summary>
    public List<string> Focused()
    {
        return Invoked("Blazor._internal.domWrapper.focus")
            .Select(invocation => ((ElementReference) invocation.Arguments[0]!).Id)
            .ToList();
    }

    public string LastFocused() => Focused().Should().NotBeEmpty().And.Subject.Last();

    /// <summary>
    /// What the dialog that opened last was handed: the control focus goes back to as it closes, and where it goes
    /// should that control have left the page by then.
    /// </summary>
    public DialogFocus LastDialogOpened()
    {
        IReadOnlyList<object?> arguments = Invoked("quartzDashboardDialog.open").Should().NotBeEmpty().And.Subject.Last().Arguments;
        return new DialogFocus(IdAt(1), IdAt(2));

        string? IdAt(int index) => index < arguments.Count && arguments[index] is ElementReference reference ? reference.Id : null;
    }

    /// <summary>
    /// The ids of the elements a dialog gives focus to as it closes, <see langword="null" /> for one it was not handed.
    /// </summary>
    public sealed record DialogFocus(string? ReturnFocus, string? ReturnFocusFallback);

    /// <summary>
    /// An accessor that answers one request, for a case about what the request's cookies said.
    /// </summary>
    private sealed class FixedHttpContextAccessor(HttpContext context) : IHttpContextAccessor
    {
        public HttpContext? HttpContext { get; set; } = context;
    }
}

/// <summary>
/// The entries a component's actions left, read as a test reads them: at once.
/// </summary>
internal static class DashboardActionLogReading
{
    public static IReadOnlyList<DashboardActionLogEntry> GetLatest(this DashboardActionLog log, int maxCount = 25)
    {
        return log.ReadLatest(schedulerName: null, via: null, maxCount).AsTask().GetAwaiter().GetResult();
    }
}
