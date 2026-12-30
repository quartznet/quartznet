using System.Reflection;
using System.Text.Json;

using Bunit;
using Bunit.TestDoubles;

using FakeItEasy;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Endpoints;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

using Quartz.Dashboard.Components.Layout;
using Quartz.Dashboard.Components.Pages;
using Quartz.Dashboard.Services;

namespace Quartz.Tests.AspNetCore.Dashboard.Components;

/// <summary>
/// A bUnit context carrying what the dashboard's pages inject, with <see cref="SchedulerName" /> the active
/// scheduler, so a page can be rendered by naming it.
/// </summary>
/// <remarks>
/// <para>
/// The data source is a stand-in <see cref="IQuartzApiClient" />: a scheduler with no jobs and no triggers,
/// running the firings a test puts in <see cref="Executing" />. <see cref="Api" /> is a fake wrapping it, so
/// a test can answer or fail one call of its own and ask which calls were made; a call no test answers goes
/// to the stand-in. The rest are the real services, because they are the ones the pages talk to and they
/// are cheap.
/// </para>
/// <para>
/// The time zone is pinned to UTC: <see cref="SchedulerState" /> formats every timestamp in the selected
/// zone, which otherwise is the machine's and makes rendered text machine-dependent. The clock is a fake
/// one that a test moves, which is what the Overview's and Execution History's once-a-second refreshes
/// tick on.
/// </para>
/// </remarks>
internal sealed class DashboardComponentContext : BunitContext
{
    public const string SchedulerName = "acme";

    /// <summary>When every firing these tests describe fired: before the clock's 14:23.</summary>
    public static readonly DateTimeOffset FiredAt = new(2026, 10, 5, 14, 0, 0, TimeSpan.Zero);

    private static readonly JsonSerializerOptions historySerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    /// <param name="requestCookies">
    /// The request's <c>Cookie</c> header, as the browser sends it, for a case about the display preferences a page is
    /// painted with. A context given some leaves the time zone to them rather than pinning it to UTC.
    /// </param>
    /// <param name="navigation">The browser, for a case that decides when it answers; bUnit's own answers at once.</param>
    public DashboardComponentContext(string? requestCookies = null, NavigationManager? navigation = null)
    {
        IQuartzApiClient api = DispatchProxy.Create<IQuartzApiClient, EmptySchedulerApiClient>();
        Executing = ((EmptySchedulerApiClient) (object) api).Executing;
        Api = A.Fake<IQuartzApiClient>(options => options.Wrapping(api));
        Clock = new FakeTimeProvider(PinnedNow);

        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddSingleton(Api);
        Services.AddSingleton<TimeProvider>(Clock);
        Services.AddSingleton(Options.Create(new QuartzDashboardOptions()));
        if (navigation is not null)
        {
            Services.AddSingleton(navigation);
        }

        // The request the page was rendered for, which is where the cookies come from. A case about the display
        // preferences supplies one carrying them; every other case renders with no request.
        if (requestCookies is null)
        {
            Services.AddSingleton<IHttpContextAccessor>(new HttpContextAccessor());
        }
        else
        {
            DefaultHttpContext request = new();
            request.Request.Headers.Cookie = requestCookies;
            Services.AddSingleton<IHttpContextAccessor>(new FixedHttpContextAccessor(request));
        }

        // What a prerender hands the circuit, which the layout takes its display preferences from. Added before
        // anything is resolved, since that freezes the container.
        PersistentState = AddBunitPersistentComponentState();

        Services.AddSingleton<SchedulerState>();

        // What the layout asks before it draws a page. A page is mapped and no policy says anything here, so every page opens.
        Services.AddSingleton<EndpointDataSource>(new DefaultEndpointDataSource(
            new Endpoint(requestDelegate: null, new EndpointMetadataCollection(new ComponentTypeMetadata(typeof(Jobs))), nameof(Jobs))));
        Services.AddSingleton<IAuthorizationPolicyProvider>(new DefaultAuthorizationPolicyProvider(Options.Create(new AuthorizationOptions())));
        Services.AddSingleton<PageAuthorization>();
        Services.AddSingleton<ToastService>();
        Services.AddSingleton<DashboardScript>();
        Services.AddSingleton<DashboardActionLogService>();

        SchedulerState = Services.GetRequiredService<SchedulerState>();
        if (requestCookies is null)
        {
            SchedulerState.SelectedTimeZoneId = TimeZoneInfo.Utc.Id;
        }

        SchedulerState.ActiveSchedulerName = SchedulerName;
        Toasts = Services.GetRequiredService<ToastService>();
        ActionLog = Services.GetRequiredService<DashboardActionLogService>();
    }

    /// <summary>
    /// The data source the pages talk to: the stand-in scheduler, unless a test answers a call itself.
    /// </summary>
    public IQuartzApiClient Api { get; }

    /// <summary>The pages' clock: 14:23 UTC on 5 October 2026 until a test moves it.</summary>
    public FakeTimeProvider Clock { get; }

    /// <summary>
    /// The firings the scheduler reports as executing. Set before the page is rendered.
    /// </summary>
    public List<CurrentlyExecutingJobDto> Executing { get; }

    /// <summary>
    /// The persisted component state: what a case persists here before rendering is what a circuit starts from, and
    /// what the components persist when it is triggered is what a prerender would hand on.
    /// </summary>
    public BunitPersistentComponentState PersistentState { get; }

    public SchedulerState SchedulerState { get; }

    public ToastService Toasts { get; }

    public DashboardActionLogService ActionLog { get; }

    /// <summary>Where the browser is now, which is what a page navigating away moves.</summary>
    public string CurrentUri => Services.GetRequiredService<NavigationManager>().Uri;

    /// <summary>The instant the context's clock starts at: 14:23 UTC on 5 October 2026.</summary>
    public static readonly DateTimeOffset PinnedNow = new(2026, 10, 5, 14, 23, 0, TimeSpan.Zero);

    /// <summary>
    /// A zone nine hours ahead of the UTC the context pins, with no daylight saving to move it around the pinned
    /// clock.
    /// </summary>
    /// <remarks>
    /// Chosen by its offset at the pinned instant and half a year either side of it, not by
    /// <see cref="TimeZoneInfo.SupportsDaylightSavingTime" />: .NET 8 on Linux and macOS reads a zone's whole history,
    /// in which every zone nine hours ahead once kept daylight saving, so none of them qualified there.
    /// </remarks>
    public static TimeZoneInfo ZoneNineHoursAhead
    {
        get
        {
            TimeSpan nine = TimeSpan.FromHours(9);
            return TimeZoneInfo.GetSystemTimeZones().First(zone =>
                zone.GetUtcOffset(PinnedNow) == nine
                && zone.GetUtcOffset(PinnedNow.AddMonths(6)) == nine
                && zone.GetUtcOffset(PinnedNow.AddMonths(-6)) == nine);
        }
    }

    /// <summary>
    /// Moves the browser to <paramref name="relativeUri" />, which is where a page rendered next reads its query
    /// string from.
    /// </summary>
    public DashboardComponentContext Navigate(string relativeUri)
    {
        Services.GetRequiredService<NavigationManager>().NavigateTo(relativeUri);
        return this;
    }

    /// <summary>
    /// Renders <typeparamref name="TPage" /> as the body of the dashboard's layout, whose header holds the time zone
    /// picker.
    /// </summary>
    public IRenderedComponent<DashboardLayout> RenderInLayout<TPage>()
        where TPage : IComponent
    {
        return Render<DashboardLayout>(parameters => parameters.Add(x => x.Body, builder =>
        {
            builder.OpenComponent<TPage>(0);
            builder.CloseComponent();
        }));
    }

    /// <summary>
    /// The keys of <paramref name="count" /> jobs in <paramref name="group" />, named <c>job-1</c> onwards, or from
    /// <paramref name="firstIndex" />.
    /// </summary>
    public static List<JobKeyDto> JobKeys(string group, int count, int firstIndex = 1)
    {
        return [.. Enumerable.Range(firstIndex, count).Select(index => new JobKeyDto(group, "job-" + index))];
    }

    /// <summary>
    /// The keys of <paramref name="count" /> triggers in <paramref name="group" />, named <c>trigger-1</c> onwards, or
    /// from <paramref name="firstIndex" />.
    /// </summary>
    public static List<TriggerKeyDto> TriggerKeys(string group, int count, int firstIndex = 1)
    {
        return [.. Enumerable.Range(firstIndex, count).Select(index => new TriggerKeyDto(group, "trigger-" + index))];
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

    /// <summary>
    /// A page of execution history in the shape the in-process client answers with, all of it on one page.
    /// </summary>
    public static JobHistoryPageDto HistoryPage(IReadOnlyCollection<HistoryEntry> entries)
    {
        return HistoryPage(entries, page: 1, totalCount: entries.Count);
    }

    /// <summary>
    /// Page <paramref name="page" /> of execution history <paramref name="totalCount" /> rows long, holding
    /// <paramref name="entries" />, in the shape the in-process client answers with.
    /// </summary>
    public static JobHistoryPageDto HistoryPage(IReadOnlyCollection<HistoryEntry> entries, int page, int totalCount)
    {
        JsonElement payload = JsonSerializer.SerializeToElement(
            new HistoryPagePayload(Page: page, PageSize: 25, TotalCount: totalCount, Entries: entries),
            historySerializerOptions);
        return new JobHistoryPageDto(payload);
    }

    /// <summary>
    /// Answers the reads the pages make of a scheduler with no jobs and no triggers, and fails any other call,
    /// so a test that starts making one says so.
    /// </summary>
    /// <remarks>
    /// A proxy rather than a class, because the interface has some thirty members and the pages read a
    /// handful. A job group is not paused and a trigger's state is Normal, for the jobs and triggers a test
    /// lists through <see cref="Api" />.
    /// </remarks>
    public class EmptySchedulerApiClient : DispatchProxy
    {
        public List<CurrentlyExecutingJobDto> Executing { get; } = [];

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            return targetMethod?.Name switch
            {
                nameof(IQuartzApiClient.GetScheduler) => Task.FromResult(new SchedulerDetailDto(SchedulerName + "-instance", SchedulerName, "Started")),
                nameof(IQuartzApiClient.GetJobKeys) => Task.FromResult(new List<JobKeyDto>()),
                nameof(IQuartzApiClient.GetTriggerKeys) => Task.FromResult(new List<TriggerKeyDto>()),
                nameof(IQuartzApiClient.GetCurrentlyExecutingJobs) => Task.FromResult(new List<CurrentlyExecutingJobDto>(Executing)),
                nameof(IQuartzApiClient.IsJobGroupPaused) => Task.FromResult(false),
                nameof(IQuartzApiClient.GetTriggerState) => Task.FromResult("Normal"),
                nameof(IQuartzApiClient.GetJobTriggers) => Task.FromResult(new List<TriggerHeaderDto>()),
                _ => throw new NotSupportedException($"No test here expects the page to call {targetMethod?.Name}."),
            };
        }
    }

    private sealed record HistoryPagePayload(int Page, int PageSize, int TotalCount, IReadOnlyCollection<HistoryEntry> Entries);
}

/// <summary>
/// One row of execution history, written with the names the in-process client writes it with.
/// </summary>
internal sealed record HistoryEntry(
    string SchedulerName,
    string JobGroup,
    string JobName,
    string TriggerGroup,
    string TriggerName,
    DateTimeOffset FiredAtUtc,
    long DurationMs,
    bool Succeeded,
    string? ExceptionMessage);
