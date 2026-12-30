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

using Quartz.Dashboard.Services;

namespace Quartz.Dashboard.Components;

/// <summary>
/// Asks whether the visitor may have a page, for the component that opens it, and asks again whenever the visitor
/// changes: <see cref="Routes" /> in the dashboard's own document, and <see cref="DashboardPage" /> in an application's
/// router.
/// </summary>
/// <remarks>
/// The component draws the page only while <see cref="Current" /> admits the visitor, and draws another page for another
/// visitor. So a page that is not admitted any more is removed as one that is left: its timers, subscriptions and streams
/// end with it.
/// </remarks>
internal sealed class PageGate : IDisposable
{
    private readonly PageAuthorization authorization;
    private readonly SchedulerState schedulers;
    private readonly ToastService toasts;
    private readonly Func<Func<Task>, Task> dispatch;
    private readonly Action render;
    private readonly Func<Exception, Task> fail;

    private Type? page;
    private int question;
    private bool disposed;

    /// <param name="authorization">Who is asked, and says when to ask again.</param>
    /// <param name="schedulers">What the circuit has selected, which is one visitor's.</param>
    /// <param name="toasts">What the circuit has told the visitor, which is theirs as well.</param>
    /// <param name="dispatch">The component's <c>InvokeAsync</c>.</param>
    /// <param name="render">The component's <c>StateHasChanged</c>, or what ends in it: it draws what <see cref="Current" /> says.</param>
    /// <param name="fail">The component's <c>DispatchExceptionAsync</c>.</param>
    public PageGate(
        PageAuthorization authorization,
        SchedulerState schedulers,
        ToastService toasts,
        Func<Func<Task>, Task> dispatch,
        Action render,
        Func<Exception, Task> fail)
    {
        this.authorization = authorization;
        this.schedulers = schedulers;
        this.toasts = toasts;
        this.dispatch = dispatch;
        this.render = render;
        this.fail = fail;

        authorization.VisitorReported += OnVisitorReported;
    }

    /// <summary>The answer, or <see langword="null" /> while there is none about the visitor there is now.</summary>
    public PageAdmission? Current { get; private set; }

    /// <summary>
    /// Whether what is drawn took the place of a page that was open when a visitor was reported. Nobody went anywhere, so
    /// the focus that was in the page goes to the refusal, or to the page that is drawn instead.
    /// </summary>
    public bool TookPageAway { get; private set; }

    /// <summary><see cref="TookPageAway" />, for the page to act on once.</summary>
    public bool HandOverFocus()
    {
        bool took = TookPageAway;
        TookPageAway = false;
        return took;
    }

    /// <summary>Asks about <paramref name="type" />, and renders once that is answered.</summary>
    public Task Ask(Type type) => Ask(type, reported: false);

    /// <param name="type">The page.</param>
    /// <param name="reported">
    /// Whether a visitor was reported. The page is not theirs until it is known to be, so it goes at once. Otherwise the
    /// visitor went to an address, and a provider that takes its time to say who they are has not said that they changed.
    /// </param>
    private async Task Ask(Type type, bool reported)
    {
        page = type;
        int asked = ++question;
        if (Current is not null)
        {
            // While there is no answer, the page has been taken away already, and stays so until there is one.
            TookPageAway = reported && (Current.Admitted || TookPageAway);
        }

        PageAdmission answer;
        try
        {
            Task<PageAdmission> pending = authorization.Admits(type).AsTask();
            if (!pending.IsCompleted && Current is { Admitted: true } current)
            {
                bool still = reported
                    ? authorization.IsStill(current.Visitor)
                    : await authorization.IsStillOnceKnown(current.Visitor).ConfigureAwait(true);
                if (!still && asked == question && !disposed)
                {
                    // The page is not theirs while the policy takes its time.
                    Current = null;
                    render();
                }
            }

            answer = await pending.ConfigureAwait(true);
        }
        catch (Exception) when (asked != question || disposed)
        {
            return;
        }

        if (asked != question || disposed)
        {
            // Asked again since, which decides, or left: a page that is started once disposed would end the circuit.
            return;
        }

        if (answer.Admitted)
        {
            // The same visitor keeps the page they have, unless it went while nobody could say that it is them.
            TookPageAway &= Current?.Visitor != answer.Visitor;
            if (schedulers.BeginFor(answer.Visitor))
            {
                toasts.Clear();
            }
        }

        authorization.IsDrawnFor(answer);
        Current = answer;
        render();
    }

    /// <summary>
    /// <see cref="Ask(Type)" /> from an event, which nobody awaits: about <paramref name="type" />, which the visitor went
    /// to, or about the page asked about last, because a visitor was reported.
    /// A question that failed has admitted nobody, and fails as one of the component's own does.
    /// </summary>
    public void AskFromEvent(Type? type = null)
    {
        _ = dispatch(async () =>
        {
            if (disposed || (type ?? page) is not { } asked)
            {
                return;
            }

            try
            {
                await Ask(asked, reported: type is null).ConfigureAwait(true);
            }
            catch (Exception exception)
            {
                Current = null;
                render();
                await fail(exception).ConfigureAwait(true);
            }
        });
    }

    public void Dispose()
    {
        disposed = true;
        authorization.VisitorReported -= OnVisitorReported;
    }

    private void OnVisitorReported(object? sender, EventArgs e) => AskFromEvent();
}
