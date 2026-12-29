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

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Endpoints;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;

namespace Quartz.Dashboard.Services;

/// <summary>
/// Whether the visitor of a circuit may have the dashboard: whoever a request for the page's address would be answered
/// for.
/// </summary>
/// <remarks>
/// <para>
/// <c>UseAuthorization</c> asks the policy that opens the dashboard on a request. A circuit outlives its requests, and its
/// visitor can change while it is open. So the question is asked here too: by what opens a page
/// (<see cref="Components.PageGate" />), each time <see cref="AuthenticationStateProvider" /> reports a visitor, and by the
/// services that read and act for one (<see cref="StillAdmits" />).
/// </para>
/// <para>
/// What it asks is what the page's endpoint states, so it does not matter where the application said it:
/// <see cref="QuartzDashboardOptions.AuthorizationPolicy" />, <c>RequireAuthorization()</c> on what
/// <c>MapQuartzDashboard</c> returns, or its <c>FallbackPolicy</c>.
/// </para>
/// <para>
/// The visitor is the one the circuit was signed in as. A policy's authentication schemes are not run, and the policy is
/// given no resource: there is no request to do either with. A policy that needs one refuses.
/// </para>
/// <para>
/// The dashboard's own document is a request that was authorized, so for the visitor it was sent to the question has been
/// answered, by a policy that had the <c>HttpContext</c>. The document carries who that was into its circuit
/// (<see cref="StartsFor" />), and a circuit that starts for them does not ask about them. That answer ends when the
/// visitor changes, and there is none in a circuit that starts for somebody else: everybody is asked about then, the
/// visitor of the document included.
/// </para>
/// </remarks>
internal sealed class PageAuthorization : IDisposable
{
    /// <summary>What was asked last, about whom and in answer to which report of a visitor.</summary>
    private sealed record Question(Type Page, string Visitor, int Report, Task<bool> Answer);

    /// <summary>
    /// One question to the provider. What it starts can outlive it, such as a timer that reports a visitor later, so it
    /// says when it is done.
    /// </summary>
    private sealed class Lookup
    {
        /// <summary>Whether a page is asked for, which is drawn for whomever this finds.</summary>
        public bool ForPage { get; init; }

        /// <summary>Whether the provider reported somebody meanwhile.</summary>
        public bool Reported { get; set; }

        public bool Done { get; set; }
    }

    /// <summary>How often a question is put for one answer, at most, while the visitor is another one each time.</summary>
    private const int Rounds = 10;

    private readonly IOptions<QuartzDashboardOptions> options;
    private readonly IAuthorizationPolicyProvider policyProvider;
    private readonly IAuthorizationService authorizationService;
    private readonly AuthenticationStateProvider authenticationStateProvider;
    private readonly EndpointDataSource? endpoints;
    private readonly DashboardConnection? connection;

    private readonly Lock sync = new();
    private Question? last;
    private int report;

    /// <summary>Whether a page was opened in this scope. Until then nothing here is the dashboard's to refuse.</summary>
    private bool opened;

    /// <summary>
    /// Whom this scope renders the dashboard's own document for, on a request its endpoint has authorized, or
    /// <see langword="null" /> where it renders none.
    /// </summary>
    private string? documentFor;

    /// <summary>Whom the page, or its refusal, is drawn for.</summary>
    private string? drawnFor;

    /// <summary>
    /// Whom the last question about a page is about, while it is open. A policy can take longer than the provider takes to
    /// report them, and the page about to be drawn is theirs.
    /// </summary>
    private string? askedFor;

    private int pageQuestions;

    /// <summary>The lookup of the visitor that the code running now is part of, a report it makes included.</summary>
    private readonly AsyncLocal<Lookup?> lookup = new();

    /// <summary>The visitor the dashboard's own document was sent to, for as long as the circuit was with nobody else.</summary>
    private string? sentTo;

    /// <summary>The last principal and who it is, so that the same one is not hashed on every read.</summary>
    private Tuple<ClaimsPrincipal, string>? recognized;

    public PageAuthorization(
        IOptions<QuartzDashboardOptions> options,
        IAuthorizationPolicyProvider policyProvider,
        IAuthorizationService authorizationService,
        AuthenticationStateProvider authenticationStateProvider,
        EndpointDataSource? endpoints = null,
        DashboardConnection? connection = null)
    {
        this.options = options;
        this.policyProvider = policyProvider;
        this.authorizationService = authorizationService;
        this.authenticationStateProvider = authenticationStateProvider;
        this.endpoints = endpoints;
        this.connection = connection;

        authenticationStateProvider.AuthenticationStateChanged += OnVisitorReported;
    }

    /// <summary>
    /// The provider reported a visitor, and a page that is open has to ask whether it is theirs. A provider may report
    /// whomever it finds each time it is asked, and asking again for that would never end: such a report is raised only
    /// when it names somebody else than the page is drawn for.
    /// </summary>
    public event EventHandler? VisitorReported;

    public void Dispose()
    {
        authenticationStateProvider.AuthenticationStateChanged -= OnVisitorReported;
    }

    /// <summary>
    /// Says that this scope renders the dashboard's own document, for a request its endpoint has authorized, and answers
    /// who it is sent to, for the document to carry into its circuit.
    /// </summary>
    /// <param name="user">The request's visitor, for a provider that knows nobody outside a circuit.</param>
    public async ValueTask<string> SendDocument(ClaimsPrincipal user)
    {
        try
        {
            AuthenticationState visitor = await LookUpVisitor().ConfigureAwait(false);
            user = visitor.User;
        }
        catch (InvalidOperationException)
        {
            // The provider knows nobody here: the request's visitor it is.
        }

        return documentFor = Recognize(user);
    }

    /// <summary>
    /// Says who the dashboard's own document was sent to, as its circuit starts from it. <see langword="null" /> is
    /// nobody, and then everybody is asked about.
    /// </summary>
    public void StartsFor(string? visitor)
    {
        lock (sync)
        {
            sentTo = visitor;
        }
    }

    /// <summary>
    /// Whether the visitor may open <paramref name="page" />, the type of the page's component, asked anew. A page mapped
    /// more than once opens for a visitor every one of its endpoints admits.
    /// </summary>
    public async ValueTask<PageAdmission> Admits(Type page)
    {
        if (documentFor is not null)
        {
            return new PageAdmission(Admitted: true, documentFor, User: null);
        }

        // Another question can be put before this one ends, and counts instead.
        int number = Interlocked.Increment(ref pageQuestions);
        for (int round = 1; ; round++)
        {
            int asked = Volatile.Read(ref report);
            AuthenticationState state = await LookUpVisitor(forPage: true).ConfigureAwait(false);
            string visitor = Recognize(state.User);

            Question question;
            lock (sync)
            {
                question = Ask(page, visitor, asked, state.User);
                if (number == Volatile.Read(ref pageQuestions))
                {
                    askedFor = visitor;
                }
            }

            bool admitted = await question.Answer.ConfigureAwait(false);
            bool stands = await Stands(asked, visitor).ConfigureAwait(false);
            if (stands || round == Rounds)
            {
                admitted &= stands;
                lock (sync)
                {
                    opened |= admitted;
                }

                return new PageAdmission(admitted, visitor, state.User);
            }
        }
    }

    /// <summary>
    /// Says that a page, or its refusal, is drawn for the visitor <paramref name="answer" /> is about. An answer that came
    /// too late to be used is about nobody who sees anything.
    /// </summary>
    public void IsDrawnFor(PageAdmission answer)
    {
        lock (sync)
        {
            drawnFor = answer.Visitor;
            askedFor = null;
        }

        if (answer.User is { } user)
        {
            connection?.IsDrawnFor(answer.Visitor, user);
        }
    }

    /// <summary>
    /// Whether the visitor there is now may still have the dashboard. Every read and every change made for a visitor asks
    /// it first, so it holds whether or not the page has been drawn again since the visitor changed.
    /// </summary>
    /// <remarks>
    /// The answer to the last question stands for the visitor it was about, until the provider reports one. When it reports
    /// one while the question is open, the answer may be about somebody who has left, and then the question is asked again.
    /// Where no page was opened, outside a circuit as in one that never came to the dashboard, there is nothing to ask and
    /// the answer is yes.
    /// </remarks>
    public async ValueTask<bool> StillAdmits(CancellationToken cancellationToken = default)
    {
        lock (sync)
        {
            if (!opened)
            {
                return true;
            }
        }

        for (int round = 1; ; round++)
        {
            int asked = Volatile.Read(ref report);
            AuthenticationState state = await LookUpVisitor().WaitAsync(cancellationToken).ConfigureAwait(false);
            string visitor = Recognize(state.User);

            Question question;
            lock (sync)
            {
                question = last!;
                if (question.Visitor != visitor || question.Report != asked || question.Answer.IsFaulted || question.Answer.IsCanceled)
                {
                    question = Ask(question.Page, visitor, asked, state.User);
                }
            }

            bool admitted = await question.Answer.WaitAsync(cancellationToken).ConfigureAwait(false);
            bool stands = await Stands(asked, visitor).AsTask().WaitAsync(cancellationToken).ConfigureAwait(false);
            if (stands || round == Rounds)
            {
                return admitted && stands;
            }
        }
    }

    /// <summary>
    /// Whether an answer about <paramref name="visitor" /> is still about whoever is there: nobody was reported since
    /// report <paramref name="asked" />, or the same visitor was.
    /// </summary>
    private async ValueTask<bool> Stands(int asked, string visitor)
    {
        if (asked == Volatile.Read(ref report))
        {
            return true;
        }

        AuthenticationState state = await LookUpVisitor().ConfigureAwait(false);
        return Recognize(state.User) == visitor;
    }

    /// <summary>
    /// <see cref="StillAdmits" />, for what a page does on its own rather than when the visitor asks for it: it waits while
    /// the browser is gone, and then asks about whoever came back.
    /// </summary>
    public async ValueTask<bool> StillAdmitsOnceConnected(CancellationToken cancellationToken)
    {
        if (connection is not null)
        {
            await connection.WhenBack(cancellationToken).ConfigureAwait(false);
        }

        return await StillAdmits(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Whether the circuit is known, without waiting, to be with the visitor <paramref name="visitor" /> names.</summary>
    public bool IsStill(string visitor)
    {
        Task<AuthenticationState> state = LookUpVisitor(forPage: true);
        return state.IsCompletedSuccessfully && Recognize(state.Result.User) == visitor;
    }

    /// <summary><see cref="IsStill" />, for when nobody has said that the visitor changed: it waits until they are known.</summary>
    public async ValueTask<bool> IsStillOnceKnown(string visitor)
    {
        AuthenticationState state = await LookUpVisitor(forPage: true).ConfigureAwait(false);
        return Recognize(state.User) == visitor;
    }

    /// <summary>
    /// Asks the provider who the visitor is. Everything of the dashboard asks here, so that a report the provider makes
    /// because of it is told from others.
    /// </summary>
    public Task<AuthenticationState> LookUpVisitor() => LookUpVisitor(forPage: false);

    private Task<AuthenticationState> LookUpVisitor(bool forPage)
    {
        Lookup? outer = lookup.Value;
        Lookup current = new() { ForPage = forPage };
        lookup.Value = current;
        try
        {
            Task<AuthenticationState> visitor = authenticationStateProvider.GetAuthenticationStateAsync();
            if (!visitor.IsCompleted)
            {
                return Wait(visitor, current);
            }

            OnFound(visitor, current);
            return visitor;
        }
        catch
        {
            current.Done = true;
            throw;
        }
        finally
        {
            lookup.Value = outer;
        }

        async Task<AuthenticationState> Wait(Task<AuthenticationState> visitor, Lookup current)
        {
            try
            {
                return await visitor.ConfigureAwait(false);
            }
            finally
            {
                OnFound(visitor, current);
            }
        }
    }

    /// <summary>What was reported during a lookup is about whom it found.</summary>
    private void OnFound(Task<AuthenticationState> visitor, Lookup current)
    {
        current.Done = true;
        if (current.Reported)
        {
            Judge(visitor, isOwn: true, forPage: current.ForPage);
        }
    }

    private void OnVisitorReported(Task<AuthenticationState> visitor)
    {
        if (lookup.Value is not { } current)
        {
            Judge(visitor, isOwn: false, forPage: false);
        }
        else if (!current.Done)
        {
            current.Reported = true;
        }
        else if (visitor.IsCompleted)
        {
            Judge(visitor, isOwn: true, forPage: false);
        }
        else
        {
            // Whom it names decides whether it is news, so that has to be known first.
            _ = visitor.ContinueWith(OnVisitorReported, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }

    /// <summary>Has asked again what a report leaves open.</summary>
    /// <param name="visitor">Whom it is about.</param>
    /// <param name="isOwn">Whether it came from a lookup of the dashboard: then only another visitor is news.</param>
    /// <param name="forPage">Whether a page is about to be drawn for them, and need not hear of it.</param>
    private void Judge(Task<AuthenticationState> visitor, bool isOwn, bool forPage)
    {
        string? reported = visitor.IsCompletedSuccessfully ? Recognize(visitor.Result.User) : null;
        bool raise;
        lock (sync)
        {
            if (IsNews(last?.Visitor))
            {
                report++;
                if (reported is not null)
                {
                    IsSentTo(reported);
                }
            }

            raise = !forPage && IsNews(askedFor ?? drawnFor);
        }

        if (raise)
        {
            VisitorReported?.Invoke(this, EventArgs.Empty);
        }

        bool IsNews(string? known) => !isOwn || (reported is not null && known is not null && known != reported);
    }

    private string Recognize(ClaimsPrincipal user)
    {
        Tuple<ClaimsPrincipal, string>? known = recognized;
        if (known is null || !ReferenceEquals(known.Item1, user))
        {
            recognized = known = Tuple.Create(user, VisitorIdentity.Of(user));
        }

        return known.Item2;
    }

    /// <summary>Asks, and keeps the question for the services that ask next. The caller holds the lock.</summary>
    private Question Ask(Type page, string visitor, int asked, ClaimsPrincipal user)
    {
        Question question = new(page, visitor, asked, IsSentTo(visitor) ? Task.FromResult(true) : MayOpen(page, user));
        last = question;
        return question;
    }

    /// <summary>
    /// Whether <paramref name="visitor" /> is the one the document was sent to. Anybody else ends that for good, the first
    /// visitor of the circuit as well as a later one. The caller holds the lock.
    /// </summary>
    private bool IsSentTo(string visitor)
    {
        if (sentTo == visitor)
        {
            return true;
        }

        sentTo = null;
        return false;
    }

    private async Task<bool> MayOpen(Type page, ClaimsPrincipal user)
    {
        bool mapped = false;
        foreach (Endpoint endpoint in endpoints?.Endpoints ?? [])
        {
            if (endpoint.Metadata.GetMetadata<ComponentTypeMetadata>()?.Type == page)
            {
                mapped = true;
                if (!await MayOpen(endpoint, user).ConfigureAwait(false))
                {
                    return false;
                }
            }
        }

        return mapped || await MayOpen(endpoint: null, user).ConfigureAwait(false);
    }

    private async Task<bool> MayOpen(Endpoint? endpoint, ClaimsPrincipal user)
    {
        if (endpoint?.Metadata.GetMetadata<IAllowAnonymous>() is not null)
        {
            return true;
        }

        AuthorizationPolicy? policy = await PolicyOf(endpoint).ConfigureAwait(false);
        if (policy is null)
        {
            // A page that is mapped and states nothing is open. One that nothing maps was never offered: that the
            // application's router knows it does not say who may have it.
            return endpoint is not null;
        }

        AuthorizationResult result = await authorizationService.AuthorizeAsync(user, resource: null, policy).ConfigureAwait(false);
        return result.Succeeded;
    }

    /// <summary>
    /// What the endpoint is held to, the dashboard's own policy standing in where it states nothing: the application's
    /// router can know the pages though <c>MapQuartzDashboard</c> never put the policy on them.
    /// </summary>
    private Task<AuthorizationPolicy?> PolicyOf(Endpoint? endpoint)
    {
        string? policyName = options.Value.AuthorizationPolicy;
        return EndpointPolicy.IsStatedBy(endpoint) || string.IsNullOrWhiteSpace(policyName)
            ? EndpointPolicy.Of(policyProvider, endpoint)
            : AuthorizationPolicy.CombineAsync(policyProvider, [new AuthorizeAttribute(policyName)]);
    }
}

/// <summary>What the policy that opens the dashboard answered, and about which visitor.</summary>
/// <param name="Admitted">Whether they may have the page.</param>
/// <param name="Visitor">Who they are, as <see cref="VisitorIdentity" /> names them.</param>
/// <param name="User">Their principal, or <see langword="null" /> in the dashboard's own document, which does nothing for them.</param>
internal sealed record PageAdmission(bool Admitted, string Visitor, ClaimsPrincipal? User);
